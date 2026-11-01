package dev.woody.efinspector.run

import java.io.File

/** Environment variable names shared with the agent. */
object AgentEnv {
    const val STARTUP_HOOKS = "DOTNET_STARTUP_HOOKS"
    const val SOCKET = "EFINSPECTOR_SOCKET"
    const val TOKEN = "EFINSPECTOR_TOKEN"
    const val PROJECT_ROOT = "EFINSPECTOR_PROJECT_ROOT"
    const val REVEAL_PARAMS = "EFINSPECTOR_REVEAL_PARAMS"
    const val ALLOWED_HOSTS = "EFINSPECTOR_ALLOWED_HOSTS"
}

data class LaunchSettings(
    val agentPath: String,
    val socketPath: String,
    val token: String,
    val projectRoot: String?,
    val revealParameters: Boolean,
    val allowedHosts: List<String>,
)

object LaunchEnvironment {
    /**
     * Appends the agent to an existing startup hook list. Hooks already in the list, such as the one
     * `dotnet watch` adds, are kept in their order. Returns the list unchanged if the agent is already in it.
     */
    fun mergeStartupHooks(existing: String?, agentPath: String, separator: Char = File.pathSeparatorChar): String {
        val entries = existing.orEmpty().split(separator).filter { it.isNotEmpty() }
        if (entries.any { it == agentPath }) return entries.joinToString(separator.toString())
        return (entries + agentPath).joinToString(separator.toString())
    }

    /** A path containing the list separator would split into two hooks, so the agent refuses to inject it. */
    fun isUsableHookPath(agentPath: String, separator: Char = File.pathSeparatorChar): Boolean =
        agentPath.isNotEmpty() && separator !in agentPath

    /** Variables to add to the launched process. [existing] is the process environment as configured so far. */
    fun variables(existing: Map<String, String>, settings: LaunchSettings, separator: Char = File.pathSeparatorChar): Map<String, String> {
        val result = linkedMapOf(
            AgentEnv.STARTUP_HOOKS to mergeStartupHooks(existing[AgentEnv.STARTUP_HOOKS], settings.agentPath, separator),
            AgentEnv.SOCKET to settings.socketPath,
            AgentEnv.TOKEN to settings.token,
            AgentEnv.REVEAL_PARAMS to if (settings.revealParameters) "1" else "0",
            AgentEnv.ALLOWED_HOSTS to settings.allowedHosts.joinToString(","),
        )
        settings.projectRoot?.let { result[AgentEnv.PROJECT_ROOT] = it }
        return result
    }
}
