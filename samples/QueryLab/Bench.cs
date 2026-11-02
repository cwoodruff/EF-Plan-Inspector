using System.Diagnostics;
using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace QueryLab;

/// <summary>A tight loop of one simple query, for measuring the agent's overhead per query.</summary>
public static class Bench
{
    public static async Task RunAsync(int count, TextWriter output)
    {
        await using var db = new LabContext(LabDatabase.RequireConnectionString("QueryLab bench"), sensitive: false);

        // Warm up EF, the pool, the plan cache and the agent's call-site cache.
        for (var i = 0; i < 200; i++)
            Query(db, i);

        var sync = Stopwatch.StartNew();
        for (var i = 0; i < count; i++)
            Query(db, i);
        sync.Stop();

        var asyncWatch = Stopwatch.StartNew();
        for (var i = 0; i < count; i++)
            await QueryAsync(db, i);
        asyncWatch.Stop();

        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"bench: {count} queries, sync {sync.Elapsed.TotalMilliseconds / count:F4} ms/query, async {asyncWatch.Elapsed.TotalMilliseconds / count:F4} ms/query"));
    }

    private static string Query(LabContext db, int i)
    {
        var id = i % 1000 + 1;
        return db.Items.Where(x => x.Id == id).Select(x => x.Name).First(); // @line:bench-sync
    }

    private static async Task<string> QueryAsync(LabContext db, int i)
    {
        var id = i % 1000 + 1;
        return await db.Items.Where(x => x.Id == id).Select(x => x.Name).FirstAsync(); // @line:bench-async
    }
}
