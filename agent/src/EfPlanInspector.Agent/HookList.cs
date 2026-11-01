namespace EfPlanInspector.Agent;

/// <summary>Keeps child processes from loading this hook, while leaving any other hook in place.</summary>
internal static class HookList
{
    public const string Variable = "DOTNET_STARTUP_HOOKS";
    public const string AssemblyName = "EfPlanInspector.Agent";

    public static void RemoveOwnEntryFromEnvironment(string ownPath)
    {
        var current = Environment.GetEnvironmentVariable(Variable);
        if (current is null)
            return;
        var updated = RemoveOwnEntry(current, ownPath, Path.PathSeparator);
        if (updated != current)
            Environment.SetEnvironmentVariable(Variable, updated);
    }

    /// <summary>Returns the list without our entry, or null when nothing else is left.</summary>
    public static string? RemoveOwnEntry(string value, string ownPath, char separator)
    {
        var kept = value
            .Split(separator)
            .Where(entry => entry.Length > 0 && !IsOwnEntry(entry, ownPath))
            .ToArray();
        return kept.Length == 0 ? null : string.Join(separator.ToString(), kept);
    }

    private static bool IsOwnEntry(string entry, string ownPath)
    {
        var trimmed = entry.Trim();
        if (trimmed == AssemblyName)
            return true;
        if (ownPath.Length > 0 && SamePath(trimmed, ownPath))
            return true;
        return string.Equals(Path.GetFileName(trimmed), AssemblyName + ".dll", StringComparison.OrdinalIgnoreCase);
    }

    private static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), PathComparison);
        }
        catch
        {
            return false;
        }
    }

    internal static StringComparison PathComparison =>
        OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
}
