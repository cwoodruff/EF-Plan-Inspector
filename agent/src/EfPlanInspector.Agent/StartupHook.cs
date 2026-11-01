using EfPlanInspector.Agent;

/// <summary>
/// Entry point called by the runtime for every assembly listed in DOTNET_STARTUP_HOOKS.
/// It must live in the global namespace and must never throw: a failing hook ends the app's process.
/// </summary>
internal class StartupHook
{
    public static void Initialize()
    {
        try
        {
            if (ProcessFilter.IsToolingProcess(
                    System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name,
                    System.Diagnostics.Process.GetCurrentProcess().ProcessName))
                return;
            var config = AgentConfig.FromEnvironment();
            HookList.RemoveOwnEntryFromEnvironment(typeof(StartupHook).Assembly.Location);
            if (config is null)
                return;
            InspectorAgent.Start(config);
        }
        catch
        {
            // The app must keep running whatever happens here.
        }
    }
}
