using System.Collections.Concurrent;

namespace EfPlanInspector.Agent.Plans;

/// <summary>T-SQL kept as embedded .sql resources. Values always go in parameters, never into the text.</summary>
internal static class SqlResources
{
    private static readonly ConcurrentDictionary<string, string> Cache = new();

    public static string Get(string name) => Cache.GetOrAdd(name, n =>
    {
        using var stream = typeof(SqlResources).Assembly.GetManifestResourceStream("EfPlanInspector.Agent.Sql." + n + ".sql")
            ?? throw new InvalidOperationException("Missing SQL resource " + n);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    public static IEnumerable<string> Names() =>
        typeof(SqlResources).Assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith("EfPlanInspector.Agent.Sql.", StringComparison.Ordinal))
            .Select(n => n.Substring("EfPlanInspector.Agent.Sql.".Length, n.Length - "EfPlanInspector.Agent.Sql.".Length - ".sql".Length));
}
