package dev.woody.efinspector.run

import com.intellij.execution.configurations.GeneralCommandLine
import com.intellij.execution.process.ProcessInfo
import com.intellij.execution.process.ProcessListener
import com.intellij.openapi.actionSystem.DataContext
import com.intellij.openapi.diagnostic.thisLogger
import com.intellij.openapi.extensions.PluginAware
import com.intellij.openapi.extensions.PluginDescriptor
import com.intellij.openapi.project.Project
import com.jetbrains.rd.util.lifetime.Lifetime
import com.jetbrains.rider.run.PatchCommandLineExtension
import com.jetbrains.rider.run.WorkerRunInfo
import com.jetbrains.rider.runtime.DotNetExecutable
import com.jetbrains.rider.runtime.DotNetRuntime
import dev.woody.efinspector.server.InspectorService
import dev.woody.efinspector.settings.InspectorAppSettings
import dev.woody.efinspector.settings.InspectorProjectSettings

/**
 * Adds the agent to .NET processes started with Run or Debug.
 *
 * Run patches the app's own command line. Debug patches the command line of Rider's debugger worker, which
 * starts the app and passes its environment on. The worker is a .NET process too, so the agent recognizes it
 * and stays out of it (see ProcessFilter in the agent).
 */
// No @JvmDefaultWithoutCompatibility: the build compiles with -jvm-default=no-compatibility for all classes.
class InspectorPatchCommandLineExtension : PatchCommandLineExtension, PluginAware {
    override fun setPluginDescriptor(pluginDescriptor: PluginDescriptor) {
        InspectorService.pluginPath = pluginDescriptor.pluginPath
    }

    override suspend fun patchRunCommandLineSuspending(
        commandLine: GeneralCommandLine,
        dotNetRuntime: DotNetRuntime,
        dotNetExecutable: DotNetExecutable?,
        project: Project,
    ): ProcessListener? {
        val variables = launchVariables(project, commandLine.environment, commandLine.exePath) ?: return null
        commandLine.withEnvironment(variables)
        return null
    }

    override suspend fun patchDebugCommandLineSuspending(
        lifetime: Lifetime,
        workerRunInfo: WorkerRunInfo,
        processInfo: ProcessInfo?,
        dotNetExecutable: DotNetExecutable?,
        project: Project,
        dataContext: DataContext?,
    ): WorkerRunInfo {
        val commandLine = workerRunInfo.commandLine
        val existing = commandLine.environment + dotNetExecutable?.environmentVariables.orEmpty()
        val exe = dotNetExecutable?.exePath ?: commandLine.exePath
        val variables = launchVariables(project, existing, exe) ?: return workerRunInfo
        commandLine.withEnvironment(variables)
        return workerRunInfo
    }

    private fun launchVariables(project: Project, existing: Map<String, String>, exePath: String): Map<String, String>? {
        try {
            if (!InspectorProjectSettings.getInstance(project).enabled) return null
            val agent = InspectorService.agentPath()?.toString()
            if (agent == null) {
                thisLogger().warn("EF Plan Inspector agent not found in the plugin folder.")
                return null
            }
            if (!LaunchEnvironment.isUsableHookPath(agent)) {
                thisLogger().warn("EF Plan Inspector agent path contains the path separator and cannot be a startup hook: $agent")
                return null
            }
            val service = InspectorService.getInstance(project)
            val endpoint = service.ensureStarted()
            val app = InspectorAppSettings.getInstance()
            val settings = LaunchSettings(
                agentPath = agent,
                socketPath = endpoint.socketPath,
                token = endpoint.token,
                projectRoot = project.basePath,
                revealParameters = app.state.revealParameters,
                allowedHosts = app.allowedHostList,
            )
            service.launchStarted(exePath.substringAfterLast('/').substringAfterLast('\\'))
            return LaunchEnvironment.variables(existing, settings)
        } catch (e: Exception) {
            thisLogger().warn("EF Plan Inspector could not patch the launch", e)
            return null
        }
    }
}
