namespace EfPlanInspector.Agent.Plans;

/// <summary>
/// Plan features contact SQL Server only on this machine unless the host is listed in EFINSPECTOR_ALLOWED_HOSTS.
/// Capture is not affected.
/// </summary>
internal static class HostGuard
{
    private static readonly string[] LocalNames = { "localhost", "127.0.0.1", "::1", "(local)", ".", "(localdb)" };

    public static bool IsAllowed(string? dataSource, IReadOnlyList<string> allowedHosts)
    {
        var host = HostOf(dataSource);
        if (host is null)
            return false;
        if (LocalNames.Contains(host, StringComparer.OrdinalIgnoreCase))
            return true;
        return allowedHosts.Any(a => string.Equals(HostOf(a) ?? a, host, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The host part of a SqlClient data source: no protocol prefix, port or instance name.
    /// "tcp:localhost,1433" and "localhost\SQLEXPRESS" both give "localhost"; "(localdb)\MSSQLLocalDB" gives "(localdb)".
    /// </summary>
    public static string? HostOf(string? dataSource)
    {
        if (string.IsNullOrWhiteSpace(dataSource))
            return null;
        var text = dataSource!.Trim();
        var colon = text.IndexOf(':');
        if (colon > 0 && colon <= 5 && !text.StartsWith("[", StringComparison.Ordinal) && !LooksLikeIpv6(text))
        {
            var prefix = text.Substring(0, colon).ToLowerInvariant();
            if (prefix is "tcp" or "np" or "lpc" or "admin")
                text = text.Substring(colon + 1);
        }
        if (text.StartsWith(@"\\", StringComparison.Ordinal))
        {
            // Named pipe path: \\server\pipe\...
            var rest = text.Substring(2);
            var slash = rest.IndexOf('\\');
            var server = slash < 0 ? rest : rest.Substring(0, slash);
            return server.Length == 0 ? null : server;
        }
        if (text.StartsWith("[", StringComparison.Ordinal))
        {
            var close = text.IndexOf(']');
            return close > 0 ? text.Substring(1, close - 1) : null;
        }
        if (LooksLikeIpv6(text))
        {
            var comma = text.IndexOf(',');
            return comma > 0 ? text.Substring(0, comma) : text;
        }
        var end = text.IndexOfAny(new[] { ',', '\\' });
        var host = (end >= 0 ? text.Substring(0, end) : text).Trim();
        return host.Length == 0 ? null : host;
    }

    private static bool LooksLikeIpv6(string text) => text.Count(c => c == ':') >= 2;
}
