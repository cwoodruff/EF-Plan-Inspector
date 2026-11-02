package dev.woody.efinspector.protocol

import dev.woody.efinspector.protocol.Protocol.array
import dev.woody.efinspector.protocol.Protocol.bool
import dev.woody.efinspector.protocol.Protocol.double
import dev.woody.efinspector.protocol.Protocol.int
import dev.woody.efinspector.protocol.Protocol.long
import dev.woody.efinspector.protocol.Protocol.str
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put

/** Labels say what a plan really is. They travel with the plan from the agent. */
object PlanLabel {
    const val CACHED = "CachedPlan"
    const val LAST_ACTUAL = "LastActualPlan"
    const val QUERY_STORE = "QueryStorePlan"
    const val FRESH_COMPILE = "FreshCompile"
    const val ACTUAL_REPLAY = "ActualReplay"

    fun describe(label: String): String = when (label) {
        CACHED -> "Cached plan: the plan in SQL Server's plan cache, which the app used. Estimated rows only."
        LAST_ACTUAL -> "Last actual plan: the cached plan with actual row counts from its last execution (LAST_QUERY_PLAN_STATS)."
        QUERY_STORE -> "Query Store plan: recorded by Query Store for this query. The plan cache has no entry for it."
        FRESH_COMPILE -> "Fresh compile: compiled now for the latest captured parameter values. It is not the plan that ran."
        ACTUAL_REPLAY -> "Actual replay: the query was run again on request, with actual row counts. It is a new execution, not the one captured."
        else -> label
    }
}

object PlanStatus {
    const val OK = "ok"
    const val NO_PLAN = "noPlan"
    const val UNSUPPORTED = "unsupported"
    const val NOT_LOCAL = "notLocal"
    const val PERMISSION = "permission"
    const val REFUSED = "refused"
    const val APP_EXITED = "appExited"
    const val ERROR = "error"
}

data class PlanStats(
    val executionCount: Long,
    val totalWorkerTimeUs: Long,
    val totalElapsedTimeUs: Long,
    val totalLogicalReads: Long,
    val totalLogicalWrites: Long,
    val totalPhysicalReads: Long,
    val totalRows: Long,
    val lastWorkerTimeUs: Long,
    val lastElapsedTimeUs: Long,
    val lastLogicalReads: Long,
    val lastRows: Long,
    val minElapsedTimeUs: Long,
    val maxElapsedTimeUs: Long,
    val creationTime: String,
    val lastExecutionTime: String,
    val planGeneration: Long,
    val setOptions: Int?,
)

data class QueryStoreInfo(
    val queryId: Long,
    val planId: Long,
    val isForced: Boolean,
    val forceFailureCount: Long,
    val lastForceFailureReason: String?,
    val planType: String?,
    val firstCompile: String?,
    val lastExecution: String?,
    val countCompiles: Long,
    val isVariant: Boolean,
    val countExecutions: Long?,
    val avgDurationUs: Double?,
    val avgCpuUs: Double?,
    val avgLogicalReads: Double?,
    val avgRows: Double?,
)

data class PlanEntry(
    val label: String,
    val queryHash: String?,
    val queryPlanHash: String?,
    val statementText: String?,
    val xml: String,
    val stats: PlanStats?,
    val queryStore: QueryStoreInfo?,
)

data class Permissions(
    val viewServerPerformanceState: Boolean,
    val viewServerState: Boolean,
    val viewDatabaseState: Boolean,
    val showplan: Boolean,
    val alterScopedConfiguration: Boolean,
    val lastQueryPlanStats: Boolean,
    val productVersion: String,
    val database: String,
) {
    val canReadPlanCache: Boolean get() = viewServerPerformanceState || viewServerState
}

data class PlanResult(
    val status: String,
    val message: String?,
    val notes: List<String>,
    val permissions: Permissions?,
    val plans: List<PlanEntry>,
) {
    companion object {
        fun failed(status: String, message: String) = PlanResult(status, message, emptyList(), null, emptyList())
    }
}

/** Background snapshot of a statement's plans, sent once after its first execution. */
data class Snapshot(val sqlHash: String, val result: PlanResult) : AgentMessage

/** The agent's answer to a [PlanRequest]. */
data class PlanResponse(val requestId: Long, val kind: String, val sqlHash: String, val result: PlanResult) : AgentMessage

/** Request kinds the plugin sends. Snapshot refreshes the background snapshot. */
object RequestKind {
    const val SNAPSHOT = "snapshot"
    const val ENABLE_PLAN_STATS = "enablePlanStats"
    const val COMPARE = "compare"
}

object PlanProtocol {
    fun request(requestId: Long, kind: String, sqlHash: String): String = buildJsonObject {
        put("type", "request")
        put("requestId", requestId)
        put("kind", kind)
        put("sqlHash", sqlHash)
    }.toString()

    internal fun parseResult(obj: JsonObject?): PlanResult {
        obj ?: throw ProtocolException("missing result")
        return PlanResult(
            status = obj.str("status") ?: PlanStatus.ERROR,
            message = obj.str("message"),
            notes = obj.array("notes").map { (it as? kotlinx.serialization.json.JsonPrimitive)?.content.orEmpty() },
            permissions = (obj["permissions"] as? JsonObject)?.let { p ->
                Permissions(
                    viewServerPerformanceState = p.bool("viewServerPerformanceState") ?: false,
                    viewServerState = p.bool("viewServerState") ?: false,
                    viewDatabaseState = p.bool("viewDatabaseState") ?: false,
                    showplan = p.bool("showplan") ?: false,
                    alterScopedConfiguration = p.bool("alterScopedConfiguration") ?: false,
                    lastQueryPlanStats = p.bool("lastQueryPlanStats") ?: false,
                    productVersion = p.str("productVersion").orEmpty(),
                    database = p.str("database").orEmpty(),
                )
            },
            plans = obj.array("plans").map { element ->
                val e = element as? JsonObject ?: throw ProtocolException("plan is not an object")
                PlanEntry(
                    label = e.str("label").orEmpty(),
                    queryHash = e.str("queryHash"),
                    queryPlanHash = e.str("queryPlanHash"),
                    statementText = e.str("statementText"),
                    xml = e.str("xml").orEmpty(),
                    stats = (e["stats"] as? JsonObject)?.let { s ->
                        PlanStats(
                            executionCount = s.long("executionCount") ?: 0,
                            totalWorkerTimeUs = s.long("totalWorkerTimeUs") ?: 0,
                            totalElapsedTimeUs = s.long("totalElapsedTimeUs") ?: 0,
                            totalLogicalReads = s.long("totalLogicalReads") ?: 0,
                            totalLogicalWrites = s.long("totalLogicalWrites") ?: 0,
                            totalPhysicalReads = s.long("totalPhysicalReads") ?: 0,
                            totalRows = s.long("totalRows") ?: 0,
                            lastWorkerTimeUs = s.long("lastWorkerTimeUs") ?: 0,
                            lastElapsedTimeUs = s.long("lastElapsedTimeUs") ?: 0,
                            lastLogicalReads = s.long("lastLogicalReads") ?: 0,
                            lastRows = s.long("lastRows") ?: 0,
                            minElapsedTimeUs = s.long("minElapsedTimeUs") ?: 0,
                            maxElapsedTimeUs = s.long("maxElapsedTimeUs") ?: 0,
                            creationTime = s.str("creationTime").orEmpty(),
                            lastExecutionTime = s.str("lastExecutionTime").orEmpty(),
                            planGeneration = s.long("planGeneration") ?: 0,
                            setOptions = s.int("setOptions"),
                        )
                    },
                    queryStore = (e["queryStore"] as? JsonObject)?.let { q ->
                        QueryStoreInfo(
                            queryId = q.long("queryId") ?: 0,
                            planId = q.long("planId") ?: 0,
                            isForced = q.bool("isForced") ?: false,
                            forceFailureCount = q.long("forceFailureCount") ?: 0,
                            lastForceFailureReason = q.str("lastForceFailureReason"),
                            planType = q.str("planType"),
                            firstCompile = q.str("firstCompile"),
                            lastExecution = q.str("lastExecution"),
                            countCompiles = q.long("countCompiles") ?: 0,
                            isVariant = q.bool("isVariant") ?: false,
                            countExecutions = q.long("countExecutions"),
                            avgDurationUs = q.double("avgDurationUs"),
                            avgCpuUs = q.double("avgCpuUs"),
                            avgLogicalReads = q.double("avgLogicalReads"),
                            avgRows = q.double("avgRows"),
                        )
                    },
                )
            },
        )
    }
}

/** Decodes sys.dm_exec_plan_attributes set_options bits into names. */
object SetOptions {
    private val bits = listOf(
        1 to "ANSI_PADDING", 2 to "Parallel Plan", 4 to "FORCEPLAN", 8 to "CONCAT_NULL_YIELDS_NULL", 16 to "ANSI_WARNINGS",
        32 to "ANSI_NULLS", 64 to "QUOTED_IDENTIFIER", 128 to "ANSI_NULL_DFLT_ON", 256 to "ANSI_NULL_DFLT_OFF",
        512 to "NoBrowseTable", 1024 to "TriggerOneRow", 2048 to "ResyncQuery", 4096 to "ARITHABORT",
        8192 to "NUMERIC_ROUNDABORT", 16384 to "DATEFIRST", 32768 to "DATEFORMAT", 65536 to "LanguageID",
        131072 to "UPON", 262144 to "ROWCOUNT",
    )

    fun names(value: Int): List<String> = bits.filter { (bit, _) -> value and bit != 0 }.map { it.second }
}
