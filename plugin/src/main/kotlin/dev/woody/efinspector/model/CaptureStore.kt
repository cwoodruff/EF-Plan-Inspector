package dev.woody.efinspector.model

import dev.woody.efinspector.protocol.AgentDisabled
import dev.woody.efinspector.protocol.AgentMessage
import dev.woody.efinspector.protocol.CommandMessage
import dev.woody.efinspector.protocol.Dropped
import dev.woody.efinspector.protocol.Hello
import dev.woody.efinspector.protocol.PlanResponse
import dev.woody.efinspector.protocol.PlanResult
import dev.woody.efinspector.protocol.PlanStatus
import dev.woody.efinspector.protocol.RequestKind
import dev.woody.efinspector.protocol.Snapshot
import dev.woody.efinspector.protocol.Rows
import dev.woody.efinspector.protocol.SourceFrame
import java.time.Instant
import java.time.format.DateTimeParseException
import java.util.concurrent.CopyOnWriteArrayList

/** Limits that keep captured data bounded. Everything lives in memory only. */
data class CaptureLimits(
    val maxGroupsPerRun: Int = 500,
    val maxExecutionsPerGroup: Int = 200,
    val maxRuns: Int = 20,
    val nPlusOneThreshold: Int = 10,
    val nPlusOneWindowMs: Long = 1000,
)

/** One execution of a statement. */
class Execution(val command: CommandMessage, val startedAt: Instant) {
    /** Rows read by the app, once the data reader is disposed. Null for non-query commands. */
    var rows: Int? = null
}

/** Every execution of one exact SQL text within a run. */
class StatementGroup(val sqlHash: String, val sql: String) {
    val executions = ArrayDeque<Execution>()
    var count: Int = 0
        private set
    var totalMs: Double = 0.0
        private set
    var maxMs: Double = 0.0
        private set
    var lastMs: Double = 0.0
        private set
    var errors: Int = 0
        private set
    var possibleNPlusOne: Boolean = false
        private set
    var lastSeen: Instant = Instant.EPOCH
        private set

    /** Rows of the latest execution that reported a row count. */
    val lastRows: Int? get() = executions.lastOrNull { it.rows != null }?.rows

    val latest: Execution? get() = executions.lastOrNull()

    /** The innermost user frame of the latest execution that has one. */
    val sourceFrame: SourceFrame? get() = executions.lastOrNull { it.command.frames.isNotEmpty() }?.command?.frames?.first()

    private val recentStarts = ArrayDeque<Instant>()

    internal fun add(execution: Execution, limits: CaptureLimits) {
        count++
        val ms = execution.command.durationMs
        totalMs += ms
        maxMs = maxOf(maxMs, ms)
        lastMs = ms
        if (execution.command.error != null) errors++
        lastSeen = execution.startedAt
        executions.addLast(execution)
        while (executions.size > limits.maxExecutionsPerGroup) executions.removeFirst()

        // Possible N+1: the same statement many times in a short window. Once flagged, it stays flagged.
        recentStarts.addLast(execution.startedAt)
        val windowStart = execution.startedAt.minusMillis(limits.nPlusOneWindowMs)
        while (recentStarts.isNotEmpty() && recentStarts.first().isBefore(windowStart)) recentStarts.removeFirst()
        if (recentStarts.size >= limits.nPlusOneThreshold) possibleNPlusOne = true
    }
}

/** Plan results for one statement. Plans can contain parameter values, so they live in memory only. */
class PlanState {
    /** The background snapshot, or the latest refresh of it. */
    var snapshot: PlanResult? = null
        internal set

    /** Latest answer per request kind, such as compare. */
    val responses = HashMap<String, PlanResult>()

    /** Request kinds waiting for an answer. */
    val pending = HashSet<String>()
}

/** One process that loaded the agent. */
class Run(val id: Int, val hello: Hello, val connectedAt: Instant) {
    val groups = LinkedHashMap<String, StatementGroup>()
    val plans = HashMap<String, PlanState>()
    internal val byCommandId = LinkedHashMap<String, Execution>()
    var dropped: Long = 0
        internal set
    var connected: Boolean = true
        internal set
    var disabledReason: String? = null
        internal set
    var evictedGroups: Int = 0
        internal set

    val label: String get() = "#$id ${hello.processName} (pid ${hello.pid})" + if (connected) "" else ", exited"

    val commandCount: Int get() = groups.values.sumOf { it.count }
}

/** Captured data for the project. Memory only; nothing is written to disk. */
class CaptureStore(@Volatile var limits: CaptureLimits = CaptureLimits()) {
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
        synchronized(lock) {
            runs += run
            // Drop the oldest finished runs beyond the cap; a connected run is never dropped.
            while (runs.size > limits.maxRuns) {
                val oldest = runs.firstOrNull { !it.connected } ?: break
                runs -= oldest
            }
        }
        changed()
        return run
    }

    fun endRun(id: Int) {
        synchronized(lock) {
            val run = runs.find { it.id == id } ?: return@synchronized
            run.connected = false
            // Requests still waiting can't be answered any more.
            for (state in run.plans.values) {
                for (kind in state.pending) {
                    if (kind == RequestKind.SNAPSHOT && state.snapshot != null) continue
                    val failed = PlanResult.failed(PlanStatus.APP_EXITED, "The app exited before the agent answered.")
                    if (kind == RequestKind.SNAPSHOT || kind == RequestKind.ENABLE_PLAN_STATS) state.snapshot = state.snapshot ?: failed
                    else state.responses[kind] = failed
                }
                state.pending.clear()
            }
        }
        changed()
    }

    /** Records that a request was sent, so tabs can show a loading state. */
    fun markPending(runId: Int, sqlHash: String, kind: String) {
        synchronized(lock) { runs.find { it.id == runId }?.plans?.getOrPut(sqlHash, ::PlanState)?.pending?.add(kind) }
        changed()
    }

    fun apply(runId: Int, message: AgentMessage) {
        synchronized(lock) {
            val run = runs.find { it.id == runId } ?: return
            when (message) {
                is CommandMessage -> addCommand(run, message)
                is Rows -> run.byCommandId[message.commandId]?.rows = message.rows
                is Dropped -> run.dropped = message.count
                is AgentDisabled -> run.disabledReason = message.reason
                is Snapshot -> {
                    if (message.sqlHash in run.groups) run.plans.getOrPut(message.sqlHash, ::PlanState).snapshot = message.result
                }
                is PlanResponse -> {
                    val state = run.plans.getOrPut(message.sqlHash, ::PlanState)
                    state.pending.remove(message.kind)
                    when (message.kind) {
                        RequestKind.SNAPSHOT, RequestKind.ENABLE_PLAN_STATS -> state.snapshot = message.result
                        else -> state.responses[message.kind] = message.result
                    }
                }
                else -> return
            }
        }
        changed()
    }

    private fun addCommand(run: Run, message: CommandMessage) {
        val execution = Execution(message, parseInstant(message.startedAt))
        val group = run.groups.getOrPut(message.sqlHash) { StatementGroup(message.sqlHash, message.sql) }
        group.add(execution, limits)

        run.byCommandId[message.commandId] = execution
        while (run.byCommandId.size > limits.maxGroupsPerRun * 4) {
            run.byCommandId.remove(run.byCommandId.keys.first())
        }

        while (run.groups.size > limits.maxGroupsPerRun) {
            val leastRecent = run.groups.values.minBy { it.lastSeen }
            run.groups.remove(leastRecent.sqlHash)
            run.plans.remove(leastRecent.sqlHash)
            run.evictedGroups++
        }
    }

    fun snapshot(): List<Run> = synchronized(lock) { runs.toList() }

    /** Runs [block] while no message can change the store. Keep it short. */
    fun <T> read(block: () -> T): T = synchronized(lock) { block() }

    fun clear() {
        synchronized(lock) {
            runs.removeAll { !it.connected }
            runs.forEach { it.groups.clear(); it.byCommandId.clear(); it.plans.clear() }
        }
        changed()
    }

    private fun changed() = listeners.forEach { it() }

    companion object {
        fun parseInstant(text: String): Instant = try {
            Instant.parse(text)
        } catch (_: DateTimeParseException) {
            Instant.now()
        }
    }
}
