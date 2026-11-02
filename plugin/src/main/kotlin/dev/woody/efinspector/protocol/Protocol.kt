package dev.woody.efinspector.protocol

import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.doubleOrNull
import kotlinx.serialization.json.intOrNull
import kotlinx.serialization.json.longOrNull
import kotlinx.serialization.json.put

/** Newline-delimited JSON exchanged with the agent. See docs/protocol.md. */
object Protocol {
    const val VERSION = 1

    fun parse(line: String): AgentMessage {
        val obj = Json.parseToJsonElement(line) as? JsonObject
            ?: throw ProtocolException("Message is not a JSON object.")
        return when (val type = obj.str("type")) {
            "hello" -> Hello(
                protocol = obj.int("protocol") ?: 0,
                token = obj.str("token").orEmpty(),
                agentVersion = obj.str("agentVersion").orEmpty(),
                pid = obj.long("pid") ?: 0,
                processName = obj.str("processName").orEmpty(),
                runtime = obj.str("runtime").orEmpty(),
                startedAt = obj.str("startedAt").orEmpty(),
            )
            "command" -> parseCommand(obj)
            "rows" -> Rows(
                commandId = obj.str("commandId") ?: throw ProtocolException("rows without commandId"),
                rows = obj.int("rows") ?: 0,
                readCount = obj.int("readCount") ?: 0,
            )
            "dropped" -> Dropped(count = obj.long("count") ?: 0)
            "disabled" -> AgentDisabled(reason = obj.str("reason").orEmpty())
            "snapshot" -> Snapshot(
                sqlHash = obj.str("sqlHash") ?: throw ProtocolException("snapshot without sqlHash"),
                result = PlanProtocol.parseResult(obj["result"] as? JsonObject),
            )
            "response" -> PlanResponse(
                requestId = obj.long("requestId") ?: throw ProtocolException("response without requestId"),
                kind = obj.str("kind").orEmpty(),
                sqlHash = obj.str("sqlHash").orEmpty(),
                result = PlanProtocol.parseResult(obj["result"] as? JsonObject),
            )
            null -> throw ProtocolException("Message has no type.")
            else -> UnknownMessage(type, obj)
        }
    }

    fun welcome(): String = buildJsonObject {
        put("type", "welcome")
        put("protocol", VERSION)
    }.toString()

    private fun parseCommand(obj: JsonObject): CommandMessage = CommandMessage(
        commandId = obj.str("commandId") ?: throw ProtocolException("command without commandId"),
        connectionId = obj.str("connectionId").orEmpty(),
        sqlHash = obj.str("sqlHash") ?: throw ProtocolException("command without sqlHash"),
        sql = obj.str("sql").orEmpty(),
        commandType = obj.str("commandType").orEmpty(),
        executeMethod = obj.str("executeMethod").orEmpty(),
        isAsync = obj.bool("isAsync") ?: false,
        source = obj.str("source").orEmpty(),
        provider = obj.str("provider").orEmpty(),
        dataSource = obj.str("dataSource"),
        database = obj.str("database"),
        startedAt = obj.str("startedAt").orEmpty(),
        durationMs = obj.double("durationMs") ?: 0.0,
        recordsAffected = obj.int("recordsAffected"),
        logParameterValues = obj.bool("logParameterValues") ?: false,
        valuesRevealed = obj.bool("valuesRevealed") ?: false,
        parameters = obj.array("parameters").map { element ->
            val p = element as? JsonObject ?: throw ProtocolException("parameter is not an object")
            CommandParameter(
                name = p.str("name").orEmpty(),
                dbType = p.str("dbType").orEmpty(),
                providerType = p.str("providerType"),
                size = p.int("size") ?: 0,
                precision = p.int("precision") ?: 0,
                scale = p.int("scale") ?: 0,
                direction = p.str("direction").orEmpty(),
                isNull = p.bool("isNull") ?: false,
                masked = p.bool("masked") ?: false,
                value = p.str("value"),
            )
        },
        frames = obj.array("frames").map { element ->
            val f = element as? JsonObject ?: throw ProtocolException("frame is not an object")
            SourceFrame(
                method = f.str("method").orEmpty(),
                file = f.str("file").orEmpty(),
                line = f.int("line") ?: 0,
                column = f.int("column") ?: 0,
                approximate = f.bool("approximate") ?: false,
            )
        },
        callSiteSource = obj.str("callSiteSource").orEmpty(),
        error = (obj["error"] as? JsonObject)?.let {
            CommandError(type = it.str("type").orEmpty(), message = it.str("message").orEmpty(), number = it.int("number"))
        },
    )

    private fun JsonObject.primitive(name: String): JsonPrimitive? =
        when (val e = this[name]) {
            null, JsonNull -> null
            is JsonPrimitive -> e
            else -> throw ProtocolException("$name is not a primitive")
        }

    internal fun JsonObject.str(name: String): String? = primitive(name)?.let { if (it.isString) it.content else it.toString() }
    internal fun JsonObject.int(name: String): Int? = primitive(name)?.intOrNull
    internal fun JsonObject.long(name: String): Long? = primitive(name)?.longOrNull
    internal fun JsonObject.double(name: String): Double? = primitive(name)?.doubleOrNull
    internal fun JsonObject.bool(name: String): Boolean? = primitive(name)?.booleanOrNull
    internal fun JsonObject.array(name: String): List<JsonElement> = (this[name] as? JsonArray).orEmpty()
}

class ProtocolException(message: String) : RuntimeException(message)

sealed interface AgentMessage

data class Hello(
    val protocol: Int,
    val token: String,
    val agentVersion: String,
    val pid: Long,
    val processName: String,
    val runtime: String,
    val startedAt: String,
) : AgentMessage

data class CommandParameter(
    val name: String,
    val dbType: String,
    val providerType: String?,
    val size: Int,
    val precision: Int,
    val scale: Int,
    val direction: String,
    val isNull: Boolean,
    val masked: Boolean,
    val value: String?,
)

/** [approximate] means the runtime gave no line for this frame and the line is the method's first statement. */
data class SourceFrame(val method: String, val file: String, val line: Int, val column: Int, val approximate: Boolean = false)

data class CommandError(val type: String, val message: String, val number: Int?)

data class CommandMessage(
    val commandId: String,
    val connectionId: String,
    val sqlHash: String,
    val sql: String,
    val commandType: String,
    val executeMethod: String,
    val isAsync: Boolean,
    val source: String,
    val provider: String,
    val dataSource: String?,
    val database: String?,
    val startedAt: String,
    val durationMs: Double,
    val recordsAffected: Int?,
    val logParameterValues: Boolean,
    val valuesRevealed: Boolean,
    val parameters: List<CommandParameter>,
    val frames: List<SourceFrame>,
    val callSiteSource: String,
    val error: CommandError?,
) : AgentMessage

/** [rows] is EF's ReadCount minus the final read that found no row; [readCount] is EF's raw value. */
data class Rows(val commandId: String, val rows: Int, val readCount: Int) : AgentMessage

/** The agent hit an internal failure and turned itself off. The app keeps running. */
data class AgentDisabled(val reason: String) : AgentMessage

data class Dropped(val count: Long) : AgentMessage

data class UnknownMessage(val type: String, val raw: JsonObject) : AgentMessage
