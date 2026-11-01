package dev.woody.efinspector.server

import com.intellij.openapi.Disposable
import com.intellij.openapi.components.Service
import com.intellij.openapi.components.service
import com.intellij.openapi.diagnostic.thisLogger
import com.intellij.openapi.project.Project
import dev.woody.efinspector.model.CaptureStore
import dev.woody.efinspector.protocol.AgentMessage
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import java.nio.file.Files
import java.nio.file.Path
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.atomic.AtomicLong

/** Owns the socket server and the captured data for one open solution. */
@Service(Service.Level.PROJECT)
class InspectorService(private val project: Project, private val scope: CoroutineScope) : Disposable {
    val store = CaptureStore()

    private var server: AgentSocketServer? = null
    private var token: String = SocketPaths.newToken()
    private val statusListeners = CopyOnWriteArrayList<() -> Unit>()
    private val lastHelloAt = AtomicLong(0)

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

    /** Called by the run patcher. Warns when no agent says hello shortly after a launch. */
    fun launchStarted(processDescription: String) {
        val launchedAt = System.currentTimeMillis()
        setStatus("Launched $processDescription. Waiting for the agent.")
        scope.launch {
            delay(HELLO_TIMEOUT_MS)
            if (lastHelloAt.get() < launchedAt) {
                setStatus(
                    "No agent connected within ${HELLO_TIMEOUT_MS / 1000} seconds of the last launch. " +
                        "The app may not use EF Core 8 or later, may target .NET 5 or older, or may be trimmed: " +
                        "trimmed apps disable startup hooks by default (System.StartupHookProvider.IsSupported)."
                )
            }
        }
    }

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
            lastHelloAt.set(System.currentTimeMillis())
            store.startRun(session.id, session.hello)
            setStatus("Connected: ${session.hello.processName} (pid ${session.hello.pid}, ${session.hello.runtime}).")
        }

        override fun messageReceived(session: AgentSession, message: AgentMessage) {
            store.apply(session.id, message)
        }

        override fun sessionEnded(session: AgentSession) {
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
