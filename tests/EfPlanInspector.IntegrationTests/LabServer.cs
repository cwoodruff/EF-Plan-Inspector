using System.Diagnostics;
using System.Text.Json;
using EfPlanInspector.Testing;
using Microsoft.Data.SqlClient;

namespace EfPlanInspector.IntegrationTests;

/// <summary>QueryLab in serve mode (net10.0) with the agent, for tests that talk to the agent while the app runs.</summary>
public sealed class LabServer : IDisposable
{
    private readonly Process _process;
    private readonly HttpClient _http;
    private long _nextRequest = 1;

    public TestSocketServer Server { get; }

    public LabServer(RunOptions? options = null, string? connectionString = null)
    {
        var setup = Lab.Require();
        Server = new TestSocketServer(Guid.NewGuid().ToString("N"));
        var start = LabRun.Prepare(setup, new[] { "serve" }, (options ?? new RunOptions()) with { Echo = false, Reveal = true }, Server);
        if (connectionString is not null)
            start.Environment[Lab.Variable] = connectionString;
        _process = Process.Start(start)!;
        _http = new HttpClient { BaseAddress = new Uri(CaptureTests.ReadListeningUrl(_process)), Timeout = TimeSpan.FromMinutes(2) };
    }

    public async Task<string> Scenario(string name) =>
        (await _http.GetStringAsync("/scenario/" + name, TestContext.Current.CancellationToken)).Trim();

    public JsonElement Command(Func<string, bool> sqlMatches)
    {
        Assert.True(Server.WaitFor(s => s.OfType("command").Any(c => sqlMatches(c.GetProperty("sql").GetString()!)), TimeSpan.FromSeconds(20)),
            "No matching command was captured.");
        return Server.OfType("command").Last(c => sqlMatches(c.GetProperty("sql").GetString()!));
    }

    /// <summary>The background snapshot for a statement.</summary>
    public JsonElement Snapshot(string sqlHash)
    {
        Assert.True(Server.WaitFor(s => s.OfType("snapshot").Any(m => m.GetProperty("sqlHash").GetString() == sqlHash), TimeSpan.FromSeconds(60)),
            "No snapshot for " + sqlHash);
        return Server.OfType("snapshot").First(m => m.GetProperty("sqlHash").GetString() == sqlHash).GetProperty("result");
    }

    /// <summary>Sends a request to the agent and waits for its response.</summary>
    public JsonElement Request(string kind, string sqlHash)
    {
        var id = Interlocked.Increment(ref _nextRequest);
        Server.Send(JsonSerializer.Serialize(new { type = "request", requestId = id, kind, sqlHash }));
        Assert.True(Server.WaitFor(s => s.OfType("response").Any(m => m.GetProperty("requestId").GetInt64() == id), TimeSpan.FromSeconds(60)),
            $"No response to {kind}");
        return Server.OfType("response").First(m => m.GetProperty("requestId").GetInt64() == id).GetProperty("result");
    }

    public bool HasExited => _process.HasExited;

    public void Dispose()
    {
        try { _process.Kill(true); } catch { }
        _process.Dispose();
        _http.Dispose();
        Server.Dispose();
    }
}

/// <summary>Direct SQL helpers for test setup in EfInspectorTest only.</summary>
public static class Db
{
    public static SqlConnection Open(string? connectionString = null)
    {
        var connection = new SqlConnection(connectionString ?? Lab.ConnectionString());
        connection.Open();
        return connection;
    }

    public static void Execute(string sql, string? connectionString = null)
    {
        using var connection = Open(connectionString);
        using var command = new SqlCommand(sql, connection);
        command.ExecuteNonQuery();
    }

    public static object? Scalar(string sql)
    {
        using var connection = Open();
        using var command = new SqlCommand(sql, connection);
        return command.ExecuteScalar();
    }

    /// <summary>Clears plans for EfInspectorTest only. Never DBCC FREEPROCCACHE.</summary>
    public static void ClearPlanCache() => Execute("ALTER DATABASE SCOPED CONFIGURATION CLEAR PROCEDURE_CACHE;");

    public static List<string> Plans(SqlCommand command)
    {
        var plans = new List<string>();
        using var reader = command.ExecuteReader();
        do
        {
            if (reader.FieldCount == 1 && reader.GetName(0).Contains("Showplan"))
                while (reader.Read())
                    plans.Add(reader.GetString(0));
        }
        while (reader.NextResult());
        return plans;
    }
}

public static class PlanJson
{
    public static IEnumerable<JsonElement> Plans(this JsonElement result, string? label = null) =>
        result.GetProperty("plans").EnumerateArray().Where(p => label is null || p.GetProperty("label").GetString() == label);

    public static string Status(this JsonElement result) => result.GetProperty("status").GetString()!;

    public static IEnumerable<string> Notes(this JsonElement result) => result.GetProperty("notes").EnumerateArray().Select(n => n.GetString()!);

    public static string Xml(this JsonElement plan) => plan.GetProperty("xml").GetString()!;

    public static string? CompiledValue(string xml) =>
        System.Text.RegularExpressions.Regex.Match(xml, "ParameterCompiledValue=\"([^\"]*)\"").Groups[1].Value is { Length: > 0 } v
            ? System.Net.WebUtility.HtmlDecode(v)
            : null;
}
