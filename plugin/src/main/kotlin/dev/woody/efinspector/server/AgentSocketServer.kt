package dev.woody.efinspector.server

import dev.woody.efinspector.protocol.AgentMessage
import dev.woody.efinspector.protocol.Hello
import dev.woody.efinspector.protocol.Protocol
import java.io.BufferedReader
import java.io.Closeable
import java.io.InputStreamReader
import java.net.StandardProtocolFamily
import java.net.UnixDomainSocketAddress
import java.nio.channels.Channels
import java.nio.channels.ServerSocketChannel
import java.nio.channels.SocketChannel
import java.nio.charset.StandardCharsets
import java.nio.file.FileSystems
import java.nio.file.Files
import java.nio.file.Path
import java.nio.file.attribute.PosixFilePermissions
import java.security.MessageDigest
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.atomic.AtomicInteger
import kotlin.concurrent.schedule

/** One connected agent, which is one run of the user's app. */
class AgentSession internal constructor(
    val id: Int,
    val hello: Hello,
    private val channel: SocketChannel,
) : Closeable {
    private val writeLock = Any()

    @Volatile
    var isOpen: Boolean = true
        private set

    fun send(line: String) {
        val bytes = (line + "\n").toByteArray(StandardCharsets.UTF_8)
        synchronized(writeLock) {
            val buffer = java.nio.ByteBuffer.wrap(bytes)
            while (buffer.hasRemaining()) channel.write(buffer)
        }
    }

    override fun close() {
        isOpen = false
        runCatching { channel.close() }
    }
}

interface AgentSessionListener {
    fun sessionStarted(session: AgentSession)
    fun messageReceived(session: AgentSession, message: AgentMessage)
    fun sessionEnded(session: AgentSession)

    /** A connection that sent a bad token or a malformed hello. Nothing from it reaches the store. */
    fun connectionRejected(reason: String) {}
}

/**
 * Unix domain socket server the agents connect to. The socket file is readable and writable by the owner only,
 * and every connection must present the token before anything it sends is accepted.
 */
class AgentSocketServer(
    val socketPath: String,
    private val token: String,
    private val listener: AgentSessionListener,
    private val helloTimeoutMs: Long = 10_000,
) : Closeable {
    private val server: ServerSocketChannel
    private val sessions = CopyOnWriteArrayList<AgentSession>()
    private val nextId = AtomicInteger(1)

    @Volatile
    private var closed = false

    init {
        require(SocketPaths.fitsLimit(socketPath)) { "Socket path is too long: $socketPath" }
        val path = Path.of(socketPath)
        Files.deleteIfExists(path)
        server = ServerSocketChannel.open(StandardProtocolFamily.UNIX)
        server.bind(UnixDomainSocketAddress.of(path))
        if (FileSystems.getDefault().supportedFileAttributeViews().contains("posix")) {
            Files.setPosixFilePermissions(path, PosixFilePermissions.fromString("rw-------"))
        }
        Thread(::acceptLoop, "EF Plan Inspector socket").apply { isDaemon = true }.start()
    }

    private fun acceptLoop() {
        while (!closed) {
            val channel = try {
                server.accept()
            } catch (_: Exception) {
                if (closed) return else continue
            }
            Thread({ serve(channel) }, "EF Plan Inspector agent").apply { isDaemon = true }.start()
        }
    }

    private fun serve(channel: SocketChannel) {
        val reader = BufferedReader(InputStreamReader(Channels.newInputStream(channel), StandardCharsets.UTF_8), 64 * 1024)
        // A connection that never says hello must not hold a thread forever.
        val watchdog = helloTimer.schedule(helloTimeoutMs) { runCatching { channel.close() } }
        val hello = try {
            reader.readLine()?.let { Protocol.parse(it) } as? Hello
        } catch (_: Exception) {
            null
        } finally {
            watchdog.cancel()
        }
        if (hello == null || !tokenMatches(hello.token)) {
            listener.connectionRejected(if (hello == null) "The agent did not send a valid hello." else "The agent sent a wrong token.")
            runCatching { channel.close() }
            return
        }

        val session = AgentSession(nextId.getAndIncrement(), hello, channel)
        sessions += session
        try {
            session.send(Protocol.welcome())
            listener.sessionStarted(session)
            while (!closed) {
                val line = reader.readLine() ?: break
                if (line.isBlank()) continue
                val message = try {
                    Protocol.parse(line)
                } catch (_: Exception) {
                    continue
                }
                listener.messageReceived(session, message)
            }
        } catch (_: Exception) {
            // The app exited or the connection broke; the session simply ends.
        } finally {
            session.close()
            sessions -= session
            listener.sessionEnded(session)
        }
    }

    private companion object {
        val helloTimer = java.util.Timer("EF Plan Inspector hello timeout", true)
    }

    private fun tokenMatches(candidate: String): Boolean =
        MessageDigest.isEqual(candidate.toByteArray(StandardCharsets.UTF_8), token.toByteArray(StandardCharsets.UTF_8))

    val activeSessions: List<AgentSession> get() = sessions.toList()

    override fun close() {
        closed = true
        sessions.forEach { it.close() }
        runCatching { server.close() }
        runCatching { Files.deleteIfExists(Path.of(socketPath)) }
    }
}
