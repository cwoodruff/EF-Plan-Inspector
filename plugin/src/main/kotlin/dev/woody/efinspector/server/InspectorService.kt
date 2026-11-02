package dev.woody.efinspector.server

import com.intellij.openapi.Disposable
import com.intellij.openapi.components.Service
import com.intellij.openapi.components.service
import com.intellij.openapi.diagnostic.thisLogger
import com.intellij.openapi.project.Project
import dev.woody.efinspector.model.CaptureStore
import dev.woody.efinspector.protocol.AgentMessage
import dev.woody.efinspector.protocol.PlanProtocol
import dev.woody.efinspector.settings.InspectorAppSettings
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import java.nio.file.Files
import java.nio.file.Path
import java.util.concurrent.CopyOnWriteArrayList

/** Owns the socket server and the captured data for one open solution. */
@Service(Service.Level.PROJECT)
class InspectorService(private val project: Project, private val scope: CoroutineScope) : Disposable {
    val store = CaptureStore()

    private var server: AgentSocketServer? = null
    private var token: String = SocketPaths.newToken()
    private val statusListeners = CopyOnWriteArrayList<() -> Unit>()
    private val sessions = java.util.concurrent.ConcurrentHashMap<Int, AgentSession>()
    private val nextRequestId = java.util.concurrent.atomic.AtomicLong(1)
    private val launches = ArrayList<Long>()
    private val hellos = ArrayList<Long>()

    @Volatile
    var status: String = "Waiting for a run. Start the app with Run or Debug."
        private set

    data class Endpoint(val socketPath: String, val token: String)

    @Synchronized
    fun ensureStarted(): Endpoint {
        server?.let { return Endpoint(it.socketPath, token) }
        var path = SocketPaths.newSocketPath()
        while (Files.exists(Path.of(path))) path = SocketPaths.newSocketPath()
        token = SocketPaths.newToken()
        server = AgentSocketServer(path, token, Listener())
        return Endpoint(path, token)
    }

    /** Called by the run patcher. Warns when fewer agents say hello than were launched. */
    fun launchStarted(processDescription: String) {
        val launchedAt = System.currentTimeMillis()
        synchronized(launches) { launches += launchedAt }
        setStatus("Launched $processDescription. Waiting for the agent.")
        scope.launch {
            delay(HELLO_TIMEOUT_MS)
            val (launched, connected) = synchronized(launches) {
                launches.count { it >= launchedAt } to hellos.count { it >= launchedAt }
            }
            if (connected < launched) {
                setStatus(
                    "No agent connected within ${HELLO_TIMEOUT_MS / 1000} seconds of launching $processDescription. " +
                        "The app may not use EF Core 8 or later, may target .NET 5 or older, or may be trimmed: " +
                        "trimmed apps disable startup hooks by default (System.StartupHookProvider.IsSupported)."
                )
            }
        }
    }

    /**
     * Asks the agent of a running app for plan work. Returns false when the app has exited, because
     * the agent, the connection and the parameter values only exist inside it.
     */
    fun request(runId: Int, kind: String, sqlHash: String): Boolean {
        val session = sessions[runId]?.takeIf { it.isOpen } ?: return false
        store.markPending(runId, sqlHash, kind)
        return try {
            session.send(PlanProtocol.request(nextRequestId.getAndIncrement(), kind, sqlHash))
            true
        } catch (e: Exception) {
            thisLogger().info("EF Plan Inspector could not send a request", e)
            false
        }
    }

    fun isConnected(runId: Int): Boolean = sessions[runId]?.isOpen == true

    fun addStatusListener(listener: () -> Unit) {
        statusListeners += listener
    }

    fun removeStatusListener(listener: () -> Unit) {
        statusListeners -= listener
    }

    private fun setStatus(text: String) {
        status = text
        statusListeners.forEach { it() }
    }

    private inner class Listener : AgentSessionListener {
        override fun sessionStarted(session: AgentSession) {
            synchronized(launches) {
                hellos += System.currentTimeMillis()
                val cutoff = System.currentTimeMillis() - 60_000
                launches.removeAll { it < cutoff }
                hellos.removeAll { it < cutoff }
            }
            store.limits = InspectorAppSettings.getInstance().limits()
            sessions[session.id] = session
            store.startRun(session.id, session.hello)
            setStatus("Connected: ${session.hello.processName} (pid ${session.hello.pid}, ${session.hello.runtime}).")
        }

        override fun messageReceived(session: AgentSession, message: AgentMessage) {
            store.apply(session.id, message)
        }

        override fun sessionEnded(session: AgentSession) {
            sessions.remove(session.id)
            store.endRun(session.id)
            setStatus("${session.hello.processName} (pid ${session.hello.pid}) exited.")
        }

        override fun connectionRejected(reason: String) {
            thisLogger().warn("EF Plan Inspector rejected a connection: $reason")
        }
    }

    override fun dispose() {
        server?.close()
        server = null
    }

    companion object {
        const val HELLO_TIMEOUT_MS = 5_000L

        fun getInstance(project: Project): InspectorService = project.service()

        /** Set from the plugin descriptor when the platform creates the patch extension. */
        @Volatile
        var pluginPath: Path? = null

        /** The agent ships in the plugin's agent/ folder; prepareSandbox and buildPlugin copy it there. */
        fun agentPath(): Path? {
            val path = pluginPath?.resolve("agent")?.resolve("EfPlanInspector.Agent.dll") ?: return null
            return if (Files.isRegularFile(path)) path else null
        }
    }
}
