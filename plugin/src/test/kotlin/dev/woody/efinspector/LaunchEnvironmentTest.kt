package dev.woody.efinspector

import dev.woody.efinspector.run.AgentEnv
import dev.woody.efinspector.run.LaunchEnvironment
import dev.woody.efinspector.run.LaunchSettings
import dev.woody.efinspector.server.SocketPaths
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertFalse
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.Test

class LaunchEnvironmentTest {
    private val agent = "/Users/me/Library/Application Support/JetBrains/Rider2026.2/plugins/ef-plan-inspector/agent/EfPlanInspector.Agent.dll"

    @Test
    fun `empty hook list becomes the agent alone`() {
        assertEquals(agent, LaunchEnvironment.mergeStartupHooks(null, agent, ':'))
        assertEquals(agent, LaunchEnvironment.mergeStartupHooks("", agent, ':'))
    }

    @Test
    fun `existing hooks are kept in front`() {
        assertEquals("/watch/Hook.dll:$agent", LaunchEnvironment.mergeStartupHooks("/watch/Hook.dll", agent, ':'))
        assertEquals("C:\\a\\One.dll;C:\\p\\Agent.dll", LaunchEnvironment.mergeStartupHooks("C:\\a\\One.dll", "C:\\p\\Agent.dll", ';'))
    }

    @Test
    fun `agent already present is not added twice`() {
        assertEquals("/watch/Hook.dll:$agent", LaunchEnvironment.mergeStartupHooks("/watch/Hook.dll:$agent", agent, ':'))
    }

    @Test
    fun `a path with a space is usable but one with the separator is not`() {
        assertTrue(LaunchEnvironment.isUsableHookPath(agent, ':'))
        assertFalse(LaunchEnvironment.isUsableHookPath("/odd:folder/EfPlanInspector.Agent.dll", ':'))
        assertFalse(LaunchEnvironment.isUsableHookPath("C:\\a;b\\EfPlanInspector.Agent.dll", ';'))
    }

    @Test
    fun `variables carry every setting`() {
        val settings = LaunchSettings(agent, "/tmp/efpi-1234abcd.sock", "tok", "/work/app", revealParameters = false, allowedHosts = listOf("db1", "db2"))
        val vars = LaunchEnvironment.variables(mapOf(AgentEnv.STARTUP_HOOKS to "/watch/Hook.dll"), settings, ':')
        assertEquals("/watch/Hook.dll:$agent", vars[AgentEnv.STARTUP_HOOKS])
        assertEquals("/tmp/efpi-1234abcd.sock", vars[AgentEnv.SOCKET])
        assertEquals("tok", vars[AgentEnv.TOKEN])
        assertEquals("/work/app", vars[AgentEnv.PROJECT_ROOT])
        assertEquals("0", vars[AgentEnv.REVEAL_PARAMS])
        assertEquals("db1,db2", vars[AgentEnv.ALLOWED_HOSTS])
    }

    @Test
    fun `socket paths stay short and in tmp`() {
        repeat(20) {
            val path = SocketPaths.newSocketPath(windows = false)
            assertTrue(path.matches(Regex("/tmp/efpi-[0-9a-f]{8}\\.sock")), path)
            assertTrue(SocketPaths.fitsLimit(path))
        }
        val windows = SocketPaths.newSocketPath(windows = true, windowsTemp = "C:\\Users\\me\\AppData\\Local\\Temp")
        assertTrue(windows.startsWith("C:\\Users\\me\\AppData\\Local\\Temp"), windows)
    }

    @Test
    fun `path length limit counts bytes`() {
        assertTrue(SocketPaths.fitsLimit("/tmp/" + "a".repeat(98)))
        assertFalse(SocketPaths.fitsLimit("/tmp/" + "a".repeat(99)))
        assertFalse(SocketPaths.fitsLimit("/tmp/" + "\u00e9".repeat(50)))
    }

    @Test
    fun `tokens are long and random`() {
        val a = SocketPaths.newToken()
        val b = SocketPaths.newToken()
        assertEquals(64, a.length)
        assertTrue(a != b)
    }
}
