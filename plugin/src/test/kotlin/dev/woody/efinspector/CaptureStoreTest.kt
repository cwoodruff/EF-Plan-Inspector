package dev.woody.efinspector

import dev.woody.efinspector.model.CaptureLimits
import dev.woody.efinspector.model.CaptureStore
import dev.woody.efinspector.protocol.AgentDisabled
import dev.woody.efinspector.protocol.CommandMessage
import dev.woody.efinspector.protocol.Dropped
import dev.woody.efinspector.protocol.Hello
import dev.woody.efinspector.protocol.Protocol
import dev.woody.efinspector.protocol.Rows
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertFalse
import org.junit.jupiter.api.Assertions.assertNull
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.Test
import java.time.Instant

class CaptureStoreTest {
    private val base = Protocol.parse(Fixtures.protocolLines("command-masked.ndjson").single()) as CommandMessage
    private val hello = Hello(1, "t", "0.1.0", 1, "App", ".NET 10", "")
    private val t0 = Instant.parse("2026-11-01T12:00:00Z")

    private fun command(id: Int, hash: String = "h1", sql: String = "SELECT $hash", ms: Double = 1.0, atMs: Long = id * 1000L, error: Boolean = false) =
        base.copy(
            commandId = "c$id",
            sqlHash = hash,
            sql = sql,
            durationMs = ms,
            startedAt = t0.plusMillis(atMs).toString(),
            error = if (error) dev.woody.efinspector.protocol.CommandError("X", "boom", 1) else null,
        )

    @Test
    fun `groups executions by sql hash with timing totals`() {
        val store = CaptureStore()
        store.startRun(1, hello)
        store.apply(1, command(1, "a", ms = 2.0))
        store.apply(1, command(2, "a", ms = 6.0))
        store.apply(1, command(3, "b", ms = 1.0, error = true))
        store.apply(1, command(4, "a", ms = 4.0))

        val run = store.snapshot().single()
        assertEquals(2, run.groups.size)
        val a = run.groups.getValue("a")
        assertEquals(3, a.count)
        assertEquals(12.0, a.totalMs)
        assertEquals(6.0, a.maxMs)
        assertEquals(4.0, a.lastMs)
        assertEquals(0, a.errors)
        assertEquals(1, run.groups.getValue("b").errors)
        assertEquals(4, run.commandCount)
        assertEquals("QueryLab.Scenarios.SyncQuery", a.sourceFrame?.method)
    }

    @Test
    fun `rows attach to their execution`() {
        val store = CaptureStore()
        store.startRun(1, hello)
        store.apply(1, command(1))
        assertNull(store.snapshot().single().groups.getValue("h1").lastRows)
        store.apply(1, Rows("c1", 37, 38))
        assertEquals(37, store.snapshot().single().groups.getValue("h1").lastRows)
        store.apply(1, Rows("unknown", 5, 6))
    }

    @Test
    fun `flags possible n plus one when a statement repeats inside the window`() {
        val store = CaptureStore(CaptureLimits(nPlusOneThreshold = 5, nPlusOneWindowMs = 1000))
        store.startRun(1, hello)
        for (i in 1..4) store.apply(1, command(i, "loop", atMs = i * 100L))
        assertFalse(store.snapshot().single().groups.getValue("loop").possibleNPlusOne)
        store.apply(1, command(5, "loop", atMs = 500))
        assertTrue(store.snapshot().single().groups.getValue("loop").possibleNPlusOne)
    }

    @Test
    fun `slow repeats are not n plus one`() {
        val store = CaptureStore(CaptureLimits(nPlusOneThreshold = 3, nPlusOneWindowMs = 1000))
        store.startRun(1, hello)
        for (i in 1..10) store.apply(1, command(i, "slow", atMs = i * 2000L))
        assertFalse(store.snapshot().single().groups.getValue("slow").possibleNPlusOne)
    }

    @Test
    fun `caps groups per run by dropping the least recent`() {
        val store = CaptureStore(CaptureLimits(maxGroupsPerRun = 3))
        store.startRun(1, hello)
        for (i in 1..5) store.apply(1, command(i, "g$i"))
        val run = store.snapshot().single()
        assertEquals(listOf("g3", "g4", "g5"), run.groups.keys.toList())
        assertEquals(2, run.evictedGroups)
    }

    @Test
    fun `caps executions per group but keeps counting`() {
        val store = CaptureStore(CaptureLimits(maxExecutionsPerGroup = 10))
        store.startRun(1, hello)
        for (i in 1..25) store.apply(1, command(i))
        val group = store.snapshot().single().groups.getValue("h1")
        assertEquals(10, group.executions.size)
        assertEquals(25, group.count)
        assertEquals("c25", group.latest?.command?.commandId)
    }

    @Test
    fun `caps runs but never drops a connected one`() {
        val store = CaptureStore(CaptureLimits(maxRuns = 2))
        store.startRun(1, hello); store.endRun(1)
        store.startRun(2, hello)
        store.startRun(3, hello)
        assertEquals(listOf(2, 3), store.snapshot().map { it.id })
        store.startRun(4, hello)
        assertEquals(listOf(2, 3, 4), store.snapshot().map { it.id })
    }

    @Test
    fun `records dropped counts and agent failures`() {
        val store = CaptureStore()
        store.startRun(1, hello)
        store.apply(1, Dropped(7))
        store.apply(1, AgentDisabled("broken"))
        val run = store.snapshot().single()
        assertEquals(7, run.dropped)
        assertEquals("broken", run.disabledReason)
    }

    @Test
    fun `clear keeps connected runs but empties them`() {
        val store = CaptureStore()
        store.startRun(1, hello); store.apply(1, command(1)); store.endRun(1)
        store.startRun(2, hello); store.apply(2, command(2))
        store.clear()
        val runs = store.snapshot()
        assertEquals(listOf(2), runs.map { it.id })
        assertTrue(runs.single().groups.isEmpty())
    }

    @Test
    fun `listeners hear every change`() {
        val store = CaptureStore()
        var calls = 0
        store.addListener { calls++ }
        store.startRun(1, hello)
        store.apply(1, command(1))
        store.endRun(1)
        assertEquals(3, calls)
    }
}
