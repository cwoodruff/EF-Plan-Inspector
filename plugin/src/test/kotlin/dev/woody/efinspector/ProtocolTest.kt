package dev.woody.efinspector

import dev.woody.efinspector.protocol.AgentDisabled
import dev.woody.efinspector.protocol.CommandMessage
import dev.woody.efinspector.protocol.Dropped
import dev.woody.efinspector.protocol.Hello
import dev.woody.efinspector.protocol.Protocol
import dev.woody.efinspector.protocol.ProtocolException
import dev.woody.efinspector.protocol.Rows
import dev.woody.efinspector.protocol.UnknownMessage
import kotlinx.serialization.json.Json
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertFalse
import org.junit.jupiter.api.Assertions.assertNull
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.Test
import org.junit.jupiter.api.assertThrows

/** The plugin's half of the wire contract, read from the same fixtures the agent's tests write. */
class ProtocolTest {
    private fun single(name: String) = Protocol.parse(Fixtures.protocolLines(name).single())

    @Test
    fun `reads hello`() {
        val hello = single("hello.ndjson") as Hello
        assertEquals(1, hello.protocol)
        assertEquals("0123456789abcdef", hello.token)
        assertEquals(4242, hello.pid)
        assertEquals("QueryLab", hello.processName)
        assertEquals(".NET 10.0.13", hello.runtime)
    }

    @Test
    fun `reads a masked command`() {
        val c = single("command-masked.ndjson") as CommandMessage
        assertEquals("4f1c2a7e-0d3b-4c55-9a51-1f2e3d4c5b6a", c.commandId)
        assertEquals("SELECT 1", c.sql)
        assertEquals("e004ebd5b5532a4b", c.sqlHash)
        assertEquals("ExecuteReader", c.executeMethod)
        assertTrue(c.isAsync)
        assertEquals("LinqQuery", c.source)
        assertEquals("localhost,1433", c.dataSource)
        assertEquals(1.25, c.durationMs)
        assertNull(c.recordsAffected)
        assertFalse(c.valuesRevealed)
        assertEquals(2, c.parameters.size)
        assertTrue(c.parameters.all { it.masked && it.value == null })
        assertEquals("NVarChar", c.parameters[0].providerType)
        assertEquals(20, c.parameters[0].size)
        assertTrue(c.parameters[1].isNull)
        val frame = c.frames.single()
        assertEquals("QueryLab.Scenarios.SyncQuery", frame.method)
        assertEquals("/work/QueryLab/Scenarios.cs", frame.file)
        assertEquals(51, frame.line)
        assertFalse(frame.approximate)
        assertEquals("CommandExecuting", c.callSiteSource)
        assertNull(c.error)
    }

    @Test
    fun `reads revealed values`() {
        val c = single("command-revealed.ndjson") as CommandMessage
        assertTrue(c.valuesRevealed)
        assertTrue(c.logParameterValues)
        assertEquals("rare", c.parameters[0].value)
        assertFalse(c.parameters[0].masked)
        assertNull(c.parameters[1].value)
    }

    @Test
    fun `reads an error`() {
        val c = single("command-error.ndjson") as CommandMessage
        val error = c.error!!
        assertEquals("Microsoft.Data.SqlClient.SqlException", error.type)
        assertEquals("Invalid object name 'dbo.DoesNotExist'.", error.message)
        assertEquals(208, error.number)
        assertTrue(c.frames.isEmpty())
    }

    @Test
    fun `reads rows and dropped`() {
        assertEquals(Rows("4f1c2a7e-0d3b-4c55-9a51-1f2e3d4c5b6a", 37, 38), single("rows.ndjson"))
        assertEquals(Dropped(12), single("dropped.ndjson"))
    }

    @Test
    fun `reads disabled`() {
        val disabled = single("disabled.ndjson") as AgentDisabled
        assertTrue(disabled.reason.startsWith("System.InvalidOperationException"))
    }

    @Test
    fun `writes the welcome the agent expects`() {
        val expected = Json.parseToJsonElement(Fixtures.protocolLines("welcome.ndjson").single())
        assertEquals(expected, Json.parseToJsonElement(Protocol.welcome()))
    }

    @Test
    fun `unknown types are kept, not fatal`() {
        assertTrue(Protocol.parse("""{"type":"future","x":1}""") is UnknownMessage)
    }

    @Test
    fun `malformed messages are rejected`() {
        assertThrows<ProtocolException> { Protocol.parse("""[1,2]""") }
        assertThrows<ProtocolException> { Protocol.parse("""{"x":1}""") }
        assertThrows<ProtocolException> { Protocol.parse("""{"type":"rows"}""") }
    }
}
