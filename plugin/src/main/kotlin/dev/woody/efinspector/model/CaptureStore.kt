package dev.woody.efinspector.model

import dev.woody.efinspector.protocol.AgentMessage
import dev.woody.efinspector.protocol.CommandMessage
import dev.woody.efinspector.protocol.Dropped
import dev.woody.efinspector.protocol.Hello
import dev.woody.efinspector.protocol.Rows
import java.time.Instant
import java.util.concurrent.CopyOnWriteArrayList

/** One process that loaded the agent. */
class Run(val id: Int, val hello: Hello, val connectedAt: Instant) {
    val commands = ArrayList<CommandMessage>()
    val rows = HashMap<String, Int>()
    var dropped: Long = 0
    var connected: Boolean = true

    val label: String get() = "#$id ${hello.processName} (pid ${hello.pid})"
}

/** Captured data for the project. Memory only; nothing is written to disk. */
class CaptureStore(private val maxCommandsPerRun: Int = 50_000) {
    private val lock = Any()
    private val runs = ArrayList<Run>()
    private val listeners = CopyOnWriteArrayList<() -> Unit>()

    fun addListener(listener: () -> Unit) {
        listeners += listener
    }

    fun removeListener(listener: () -> Unit) {
        listeners -= listener
    }

    fun startRun(id: Int, hello: Hello): Run {
        val run = Run(id, hello, Instant.now())
        synchronized(lock) { runs += run }
        changed()
        return run
    }

    fun endRun(id: Int) {
        synchronized(lock) { runs.find { it.id == id }?.connected = false }
        changed()
    }

    fun apply(runId: Int, message: AgentMessage) {
        synchronized(lock) {
            val run = runs.find { it.id == runId } ?: return
            when (message) {
                is CommandMessage -> {
                    if (run.commands.size >= maxCommandsPerRun) run.commands.removeAt(0)
                    run.commands += message
                }
                is Rows -> run.rows[message.commandId] = message.rows
                is Dropped -> run.dropped = message.count
                else -> return
            }
        }
        changed()
    }

    fun snapshot(): List<Run> = synchronized(lock) { runs.toList() }

    fun <T> read(block: () -> T): T = synchronized(lock) { block() }

    fun clear() {
        synchronized(lock) { runs.clear() }
        changed()
    }

    private fun changed() = listeners.forEach { it() }
}
