package dev.woody.efinspector

import dev.woody.efinspector.model.CaptureStore
import dev.woody.efinspector.protocol.CommandMessage
import dev.woody.efinspector.protocol.Hello
import dev.woody.efinspector.protocol.PlanLabel
import dev.woody.efinspector.protocol.PlanProtocol
import dev.woody.efinspector.protocol.PlanResponse
import dev.woody.efinspector.protocol.PlanStatus
import dev.woody.efinspector.protocol.Protocol
import dev.woody.efinspector.protocol.RequestKind
import dev.woody.efinspector.protocol.SetOptions
import dev.woody.efinspector.protocol.Snapshot
import dev.woody.efinspector.ui.plan.PlanPage
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.jsonPrimitive
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertFalse
import org.junit.jupiter.api.Assertions.assertNull
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.Test

class PlanProtocolTest {
    private fun single(name: String) = Protocol.parse(Fixtures.protocolLines(name).single())

    @Test
    fun `reads a snapshot with every field`() {
        val snapshot = single("snapshot.ndjson") as Snapshot
        assertEquals("e004ebd5b5532a4b", snapshot.sqlHash)
        val result = snapshot.result
        assertEquals(PlanStatus.OK, result.status)
        assertNull(result.message)
        assertEquals(1, result.notes.size)
        val p = result.permissions!!
        assertTrue(p.canReadPlanCache && p.showplan && p.viewDatabaseState && p.alterScopedConfiguration)
        assertFalse(p.lastQueryPlanStats)
        assertEquals("17.0.4075.5", p.productVersion)
        assertEquals("EfInspectorTest", p.database)

        val cached = result.plans[0]
        assertEquals(PlanLabel.CACHED, cached.label)
        assertEquals("0x3D6AA9E29DE55BC8", cached.queryHash)
        assertTrue(cached.xml.startsWith("<ShowPlanXML"))
        val stats = cached.stats!!
        assertEquals(2, stats.executionCount)
        assertEquals(2100, stats.totalElapsedTimeUs)
        assertEquals(10, stats.lastRows)
        assertEquals(251, stats.setOptions)
        assertNull(cached.queryStore)

        val stored = result.plans[1]
        assertEquals(PlanLabel.QUERY_STORE, stored.label)
        assertNull(stored.stats)
        val qs = stored.queryStore!!
        assertEquals(12, qs.queryId)
        assertTrue(qs.isForced)
        assertEquals(9, qs.countExecutions)
        assertEquals(120.5, qs.avgDurationUs)
    }

    @Test
    fun `reads a response`() {
        val response = single("response-permission.ndjson") as PlanResponse
        assertEquals(7, response.requestId)
        assertEquals(RequestKind.COMPARE, response.kind)
        assertEquals(PlanStatus.PERMISSION, response.result.status)
        assertTrue(response.result.message!!.contains("SHOWPLAN"))
        assertNull(response.result.permissions)
    }

    @Test
    fun `reads a history response`() {
        val response = single("response-history.ndjson") as PlanResponse
        assertEquals(RequestKind.HISTORY, response.kind)
        val history = response.result.history!!
        assertEquals("READ_WRITE", history.state)
        assertEquals("ALL", history.captureMode)
        val plan = history.plans.single()
        assertEquals(34, plan.planId)
        assertTrue(plan.isForced)
        assertEquals("MANUAL", plan.forcingType)
        assertEquals(1, plan.forceFailureCount)
        assertEquals(120.5, plan.avgDurationUs)
        assertEquals(9, history.intervals.single().executions)
        assertEquals("OPTION (MAXDOP 1)", history.hints.single().text)
        assertEquals(13, history.variants.single().variantQueryId)
        assertNull(response.result.tables)
    }

    @Test
    fun `reads a tables response`() {
        val response = single("response-tables.ndjson") as PlanResponse
        val tables = response.result.tables!!
        assertEquals(2, tables.size)
        val items = tables[0]
        assertEquals(300000, items.rowCount)
        assertNull(items.error)
        assertEquals(listOf("PK_Items", "IX_Items_Category"), items.indexes.map { it.name })
        assertTrue(items.indexes[0].isPrimaryKey)
        assertEquals(411, items.indexes[1].seeks)
        val stats = items.statistics.single()
        assertEquals(4, stats.modificationCounter)
        assertEquals("2026-11-01T11:00:00", stats.lastUpdated)
        assertTrue(tables[1].error!!.contains("another database"))
    }

    @Test
    fun `writes the request the agent expects`() {
        val expected = Json.parseToJsonElement(Fixtures.protocolLines("request.ndjson").single())
        assertEquals(expected, Json.parseToJsonElement(PlanProtocol.request(7, RequestKind.COMPARE, "e004ebd5b5532a4b")))
    }

    @Test
    fun `decodes set options`() {
        assertEquals(
            listOf("ANSI_PADDING", "Parallel Plan", "CONCAT_NULL_YIELDS_NULL", "ANSI_WARNINGS", "ANSI_NULLS", "QUOTED_IDENTIFIER", "ANSI_NULL_DFLT_ON"),
            SetOptions.names(251),
        )
        assertTrue(SetOptions.names(4096).contains("ARITHABORT"))
        assertTrue(SetOptions.names(0).isEmpty())
    }

    @Test
    fun `store keeps snapshots, responses and pending requests per statement`() {
        val store = CaptureStore()
        val command = Protocol.parse(Fixtures.protocolLines("command-masked.ndjson").single()) as CommandMessage
        store.startRun(1, Hello(1, "t", "", 1, "App", "", ""))
        store.apply(1, command)
        val snapshot = single("snapshot.ndjson") as Snapshot
        store.apply(1, snapshot)
        assertEquals(PlanStatus.OK, store.snapshot().single().plans[command.sqlHash]!!.snapshot!!.status)

        store.markPending(1, command.sqlHash, RequestKind.COMPARE)
        assertTrue(store.snapshot().single().plans[command.sqlHash]!!.pending.contains(RequestKind.COMPARE))
        store.apply(1, PlanResponse(3, RequestKind.COMPARE, command.sqlHash, snapshot.result))
        val state = store.snapshot().single().plans[command.sqlHash]!!
        assertTrue(state.pending.isEmpty())
        assertEquals(2, state.responses[RequestKind.COMPARE]!!.plans.size)
    }

    @Test
    fun `pending requests fail as app exited when the run ends`() {
        val store = CaptureStore()
        val command = Protocol.parse(Fixtures.protocolLines("command-masked.ndjson").single()) as CommandMessage
        store.startRun(1, Hello(1, "t", "", 1, "App", "", ""))
        store.apply(1, command)
        store.markPending(1, command.sqlHash, RequestKind.COMPARE)
        store.endRun(1)
        val state = store.snapshot().single().plans[command.sqlHash]!!
        assertTrue(state.pending.isEmpty())
        assertEquals(PlanStatus.APP_EXITED, state.responses[RequestKind.COMPARE]!!.status)
    }

    @Test
    fun `snapshots for unknown statements are ignored`() {
        val store = CaptureStore()
        store.startRun(1, Hello(1, "t", "", 1, "App", "", ""))
        store.apply(1, single("snapshot.ndjson"))
        assertTrue(store.snapshot().single().plans.isEmpty())
    }
}

class PlanPageTest {
    private fun decode(literal: String) = Json.parseToJsonElement(literal).jsonPrimitive.content

    @Test
    fun `json string round-trips quotes, backslashes and control characters`() {
        val text = "a\"b\\c\nd\re\tf\u0001g"
        assertEquals(text, decode(PlanPage.jsonString(text)))
    }

    @Test
    fun `script end tags and markup cannot appear in the encoded string`() {
        val xml = "<ShowPlanXML><x a=\"</script><script>alert(1)</script>\"/></ShowPlanXML>"
        val encoded = PlanPage.jsonString(xml)
        assertFalse(encoded.contains("<"))
        assertFalse(encoded.contains(">"))
        assertFalse(encoded.contains("</script", ignoreCase = true))
        assertEquals(xml, decode(encoded))
    }

    @Test
    fun `unicode survives and line separators are escaped`() {
        val text = "café 中文 😀    &amp;"
        val encoded = PlanPage.jsonString(text)
        assertFalse(encoded.contains(' '))
        assertFalse(encoded.contains(' '))
        assertFalse(encoded.contains('&'))
        assertEquals(text, decode(encoded))
    }

    @Test
    fun `render script passes the plan only as an argument`() {
        val script = PlanPage.renderScript("<a>'); evil(); ('</a>", dark = true, colors = mapOf("bg" to "#000000"))
        assertTrue(script.startsWith("window.efpiRender(\""))
        assertFalse(script.contains("<a>"))
        assertTrue(script.contains("\"dark\":true"))
    }

    @Test
    fun `page inlines html-query-plan and blocks outside resources`() {
        val html = PlanPage.html
        assertTrue(html.contains("QP.showPlan") || html.contains("showPlan"))
        assertTrue(html.contains("default-src 'none'"))
        assertFalse(html.contains("url('qp_icons.png')"))
        assertTrue(html.contains("data:image/png;base64,"))
    }
}
