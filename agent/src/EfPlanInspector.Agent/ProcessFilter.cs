namespace EfPlanInspector.Agent;

/// <summary>
/// Rider adds the hook to its debugger worker's environment so that the app it starts inherits it.
/// The worker is a .NET process itself, so the agent must leave it alone, including the hook list.
/// </summary>
internal static class ProcessFilter
{
    private static readonly string[] ToolingNames = { "JetBrains.Debugger.Worker" };

    public static bool IsToolingProcess(string? entryAssemblyName, string? processName) =>
        Matches(entryAssemblyName) || Matches(processName);

    private static bool Matches(string? name) =>
        name is not null && ToolingNames.Any(t => name.StartsWith(t, StringComparison.OrdinalIgnoreCase));
}
