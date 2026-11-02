package dev.woody.efinspector

import dev.woody.efinspector.protocol.AgentMessage
import dev.woody.efinspector.protocol.Rows
import dev.woody.efinspector.server.AgentSession
import dev.woody.efinspector.server.AgentSessionListener
import dev.woody.efinspector.server.AgentSocketServer
import dev.woody.efinspector.server.SocketPaths
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertNull
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.Test
import java.io.BufferedReader
import java.io.InputStreamReader
import java.net.StandardProtocolFamily
import java.net.UnixDomainSocketAddress
import java.nio.ByteBuffer
import java.nio.channels.Channels
import java.nio.channels.SocketChannel
import java.nio.file.Files
import java.nio.file.Path
import java.nio.file.attribute.PosixFilePermissions
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

class SocketServerTest {
    private class Recorder : AgentSessionListener {
        val started = CopyOnWriteArrayList<AgentSession>()
        val messages = CopyOnWriteArrayList<AgentMessage>()
        val rejected = CopyOnWriteArrayList<String>()
        val ended = CountDownLatch(1)
        override fun sessionStarted(session: AgentSession) { started += session }
        override fun messageReceived(session: AgentSession, message: AgentMessage) { messages += message }
        override fun sessionEnded(session: AgentSession) { ended.countDown() }
        override fun connectionRejected(reason: String) { rejected += reason }
    }

    private fun connect(path: String): Pair<SocketChannel, BufferedReader> {
        val channel = SocketChannel.open(StandardProtocolFamily.UNIX)
        channel.connect(UnixDomainSocketAddress.of(path))
        return channel to BufferedReader(InputStreamReader(Channels.newInputStream(channel)))
    }

    private fun SocketChannel.send(line: String) {
        val buffer = ByteBuffer.wrap((line + "\n").toByteArray())
        while (buffer.hasRemaining()) write(buffer)
    }

    private fun hello(token: String) =
        """{"type":"hello","protocol":1,"token":"$token","agentVersion":"0.1.0","pid":1,"processName":"App","runtime":".NET","startedAt":""}"""

    @Test
    fun `accepts the right token and receives messages`() {
        val recorder = Recorder()
        AgentSocketServer(SocketPaths.newSocketPath(), "secret", recorder).use { server ->
            val perms = Files.getPosixFilePermissions(Path.of(server.socketPath))
            assertEquals(PosixFilePermissions.fromString("rw-------"), perms)

            val (channel, reader) = connect(server.socketPath)
            channel.send(hello("secret"))
            assertEquals("""{"type":"welcome","protocol":1}""", reader.readLine())
            channel.send("""{"type":"rows","commandId":"c1","rows":5,"readCount":6}""")
            channel.close()
            assertTrue(recorder.ended.await(5, TimeUnit.SECONDS))
            assertEquals(1, recorder.started.size)
            assertEquals(listOf<AgentMessage>(Rows("c1", 5, 6)), recorder.messages.toList())
        }
    }

    @Test
    fun `rejects a wrong token without a welcome`() {
        val recorder = Recorder()
        AgentSocketServer(SocketPaths.newSocketPath(), "secret", recorder).use { server ->
            val (channel, reader) = connect(server.socketPath)
            channel.send(hello("guess"))
            assertNull(reader.readLine())
            channel.close()
            val deadline = System.currentTimeMillis() + 5000
            while (recorder.rejected.isEmpty() && System.currentTimeMillis() < deadline) Thread.sleep(20)
            assertTrue(recorder.started.isEmpty())
            assertEquals(1, recorder.rejected.size)
        }
    }

    @Test
    fun `rejects a connection that does not start with hello`() {
        val recorder = Recorder()
        AgentSocketServer(SocketPaths.newSocketPath(), "secret", recorder).use { server ->
            val (channel, reader) = connect(server.socketPath)
            channel.send("""{"type":"rows","commandId":"c1","rows":5}""")
            assertNull(reader.readLine())
            channel.close()
            assertTrue(recorder.started.isEmpty())
        }
    }

    @Test
    fun `a connection that never says hello is closed after the timeout`() {
        val recorder = Recorder()
        AgentSocketServer(SocketPaths.newSocketPath(), "secret", recorder, helloTimeoutMs = 300).use { server ->
            val (channel, reader) = connect(server.socketPath)
            val started = System.nanoTime()
            assertNull(reader.readLine())
            assertTrue(System.nanoTime() - started < 5_000_000_000L)
            channel.close()
            val deadline = System.currentTimeMillis() + 5000
            while (recorder.rejected.isEmpty() && System.currentTimeMillis() < deadline) Thread.sleep(20)
            assertEquals(1, recorder.rejected.size)
        }
    }

    @Test
    fun `socket file is removed on close`() {
        val path = SocketPaths.newSocketPath()
        AgentSocketServer(path, "t", Recorder()).close()
        assertTrue(!Files.exists(Path.of(path)))
    }
}
