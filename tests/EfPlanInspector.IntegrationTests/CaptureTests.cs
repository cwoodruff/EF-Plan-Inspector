using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using EfPlanInspector.Testing;

namespace EfPlanInspector.IntegrationTests;

/// <summary>Shares process runs between tests: each (framework, scenario, options) runs once.</summary>
internal static class Runs
{
    private static readonly ConcurrentDictionary<string, Lazy<LabRun>> Cache = new();

    public static LabRun Scenario(string scenario, RunOptions options)
    {
        var setup = Lab.Require();
        var key = scenario + "|" + options;
        return Cache.GetOrAdd(key, _ => new Lazy<LabRun>(() => LabRun.Start(setup, new[] { "run", scenario }, options))).Value;
    }
}

/// <summary>Which markers each scenario's commands may come from. The first one must appear.</summary>
internal static class ScenarioLines
{
    public static readonly Dictionary<string, string[]> Expected = new()
    {
        ["sync-query"] = new[] { "sync-query" },
        ["async-query"] = new[] { "async-query" },
        ["cold-pool-async"] = new[] { "cold-pool-async" },
        ["repository"] = new[] { "repository-inner" },
        ["transaction"] = new[] { "transaction-query" },
        ["execute-update"] = new[] { "execute-update" },
        ["savechanges-batch"] = new[] { "savechanges-batch" },
        ["inlined-constant"] = new[] { "inlined-constant" },
        ["contains"] = new[] { "contains" },
        ["split-query"] = new[] { "split-query" },
        ["n-plus-one"] = new[] { "n-plus-one", "n-plus-one-customers" },
        ["tag-with"] = new[] { "tag-with" },
        ["tag-with-call-site"] = new[] { "tag-with-call-site" },
        ["recompile"] = new[] { "recompile" },
        ["failing-command"] = new[] { "failing-command" },
        ["sniffing"] = new[] { "sniffing" },
        ["rows"] = new[] { "rows" },
        ["no-parameters"] = new[] { "no-parameters" },
        ["auto-parameterized"] = new[] { "auto-parameterized" },
    };

    public static TheoryData<string, string> All()
    {
        var data = new TheoryData<string, string>();
        foreach (var framework in Lab.Frameworks)
            foreach (var scenario in Expected.Keys)
                data.Add(framework, scenario);
        return data;
    }
}

public class CaptureTests
{
    public static TheoryData<string, string> Scenarios => ScenarioLines.All();

    private static JsonElement TopFrame(JsonElement command) => command.GetProperty("frames")[0];

    [Theory]
    [InlineData("net8.0", ".NET 8.")]
    [InlineData("net10.0", ".NET 10.")]
    public void Hook_loads_without_app_changes_from_a_path_with_a_space(string framework, string runtime)
    {
        var setup = Lab.Require();
        Assert.Contains(' ', setup.AgentPath);
        var run = Runs.Scenario("sync-query", new RunOptions { Framework = framework });

        Assert.Equal(0, run.ExitCode);
        var hello = Assert.Single(run.Hellos);
        Assert.StartsWith(runtime, hello.GetProperty("runtime").GetString());
        Assert.NotEmpty(run.Commands);
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void Captures_exact_sql_and_parameters(string framework, string scenario)
    {
        var run = Runs.Scenario(scenario, new RunOptions { Framework = framework, Reveal = true });
        Assert.Equal(0, run.ExitCode);
        Assert.Equal("", run.Error);
        Assert.NotEmpty(run.Echoes);

        var commands = run.Commands.ToList();
        Assert.Equal(run.Echoes.Count, commands.Count);
        for (var i = 0; i < commands.Count; i++)
        {
            var echo = run.Echoes[i];
            var command = commands[i];
            Assert.Equal(echo.Sql, command.GetProperty("sql").GetString());
            Assert.Equal(EfPlanInspector.Agent.SqlHash.Of(echo.Sql), command.GetProperty("sqlHash").GetString());
            var parameters = command.GetProperty("parameters").EnumerateArray().ToList();
            Assert.Equal(echo.Parameters.Select(p => p.Name), parameters.Select(p => p.GetProperty("name").GetString()));
            for (var p = 0; p < parameters.Count; p++)
            {
                Assert.True(command.GetProperty("valuesRevealed").GetBoolean());
                Assert.Equal(echo.Parameters[p].Value, parameters[p].GetProperty("value").GetString(), ignoreCase: true);
            }
        }
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void Reports_the_call_site_line(string framework, string scenario)
    {
        var setup = Lab.Require();
        var run = Runs.Scenario(scenario, new RunOptions { Framework = framework, Reveal = true });
        var allowed = ScenarioLines.Expected[scenario].Select(m => setup.Markers[m]).ToList();
        var commands = run.Commands.ToList();
        Assert.NotEmpty(commands);

        foreach (var command in commands)
        {
            Assert.True(command.GetProperty("frames").GetArrayLength() > 0, $"No user frame for: {command.GetProperty("sql").GetString()}");
            var top = TopFrame(command);
            var actual = (top.GetProperty("file").GetString()!, top.GetProperty("line").GetInt32());
            Assert.Contains(actual, allowed);
        }
        var first = setup.Markers[ScenarioLines.Expected[scenario][0]];
        Assert.Contains(commands, c => TopFrame(c).GetProperty("line").GetInt32() == first.Line);
    }

    [Theory]
    [InlineData("net8.0")]
    [InlineData("net10.0")]
    public void Cold_pool_async_uses_the_connection_opening_call_site(string framework)
    {
        var setup = Lab.Require();
        var run = Runs.Scenario("cold-pool-async", new RunOptions { Framework = framework, Reveal = true });
        var command = Assert.Single(run.Commands);
        Assert.Equal(setup.Markers["cold-pool-async"].Line, TopFrame(command).GetProperty("line").GetInt32());
        Assert.Contains(command.GetProperty("callSiteSource").GetString(), new[] { "CommandExecuting", "ConnectionOpening" });
    }

    [Theory]
    [InlineData("net8.0")]
    [InlineData("net10.0")]
    public void Transaction_reports_the_query_line_not_the_begin_line(string framework)
    {
        var setup = Lab.Require();
        var run = Runs.Scenario("transaction", new RunOptions { Framework = framework, Reveal = true });
        var query = run.Commands.Single(c => c.GetProperty("sql").GetString()!.Contains("[Orders]"));
        Assert.Equal(setup.Markers["transaction-query"].Line, TopFrame(query).GetProperty("line").GetInt32());
        Assert.NotEqual(setup.Markers["transaction-begin"].Line, TopFrame(query).GetProperty("line").GetInt32());
    }

    [Theory]
    [InlineData("net8.0")]
    [InlineData("net10.0")]
    public void Repository_sends_all_user_frames_innermost_first(string framework)
    {
        var setup = Lab.Require();
        var run = Runs.Scenario("repository", new RunOptions { Framework = framework });
        var frames = Assert.Single(run.Commands).GetProperty("frames").EnumerateArray().ToList();
        Assert.True(frames.Count >= 2);
        var inner = setup.Markers["repository-inner"];
        Assert.Equal("QueryLab.Repository.ListAsync", frames[0].GetProperty("method").GetString());
        Assert.Equal(inner.File, frames[0].GetProperty("file").GetString());
        Assert.Equal(inner.Line, frames[0].GetProperty("line").GetInt32());
        // .NET 8 reports IL offset 0 for async frames in generic types, so the line comes from the PDB as the
        // method's first statement and is marked approximate. .NET 10 reports the real offset.
        Assert.Equal(framework == "net8.0", frames[0].GetProperty("approximate").GetBoolean());
        var outer = setup.Markers["repository-outer"];
        Assert.Contains(frames, f => f.GetProperty("file").GetString() == outer.File && f.GetProperty("line").GetInt32() == outer.Line);
        Assert.Contains(frames, f => f.GetProperty("method").GetString() == "QueryLab.Scenarios.RepositoryQuery");
    }

    [Theory]
    [InlineData("net8.0", "rows", 37)]
    [InlineData("net10.0", "rows", 37)]
    [InlineData("net8.0", "sync-query", 10)]
    [InlineData("net10.0", "sync-query", 10)]
    public void Row_count_matches_rows_returned(string framework, string scenario, int expected)
    {
        var run = Runs.Scenario(scenario, new RunOptions { Framework = framework, Reveal = true });
        var command = Assert.Single(run.Commands);
        var rows = Assert.Single(run.Rows, r => r.GetProperty("commandId").GetString() == command.GetProperty("commandId").GetString());
        Assert.Equal(expected, rows.GetProperty("rows").GetInt32());
        // EF counts the final Read that finds no row.
        Assert.Equal(expected + 1, rows.GetProperty("readCount").GetInt32());
        Assert.Contains($"{scenario}: {expected}", run.Output);
    }

    [Theory]
    [InlineData("net8.0")]
    [InlineData("net10.0")]
    public void Execute_update_reports_records_affected(string framework)
    {
        var run = Runs.Scenario("execute-update", new RunOptions { Framework = framework, Reveal = true });
        var command = Assert.Single(run.Commands);
        Assert.Equal(1, command.GetProperty("recordsAffected").GetInt32());
        Assert.Equal("ExecuteNonQuery", command.GetProperty("executeMethod").GetString());
    }

    [Theory]
    [InlineData("net8.0")]
    [InlineData("net10.0")]
    public void Failing_command_is_reported_and_the_app_exception_is_unchanged(string framework)
    {
        var withAgent = Runs.Scenario("failing-command", new RunOptions { Framework = framework, Reveal = true });
        var withoutAgent = Runs.Scenario("failing-command", new RunOptions { Framework = framework, WithAgent = false });

        var command = Assert.Single(withAgent.Commands);
        var error = command.GetProperty("error");
        Assert.Equal("Microsoft.Data.SqlClient.SqlException", error.GetProperty("type").GetString());
        Assert.Equal(208, error.GetProperty("number").GetInt32());
        Assert.Contains("DoesNotExist", error.GetProperty("message").GetString());

        Assert.Equal(withoutAgent.Output, withAgent.Output);
        Assert.Contains("SqlException 208", withAgent.Output);
    }

    [Theory]
    [InlineData("net8.0")]
    [InlineData("net10.0")]
    public void Values_are_masked_by_default(string framework)
    {
        var run = Runs.Scenario("sync-query", new RunOptions { Framework = framework });
        var command = Assert.Single(run.Commands);
        Assert.False(command.GetProperty("logParameterValues").GetBoolean());
        Assert.False(command.GetProperty("valuesRevealed").GetBoolean());
        var parameter = Assert.Single(command.GetProperty("parameters").EnumerateArray());
        Assert.True(parameter.GetProperty("masked").GetBoolean());
        Assert.False(parameter.TryGetProperty("value", out _));
    }

    [Theory]
    [InlineData("net8.0")]
    [InlineData("net10.0")]
    public void Sensitive_data_logging_is_reported_and_reveals_values(string framework)
    {
        var run = Runs.Scenario("sync-query", new RunOptions { Framework = framework, Sensitive = true });
        var command = Assert.Single(run.Commands);
        Assert.True(command.GetProperty("logParameterValues").GetBoolean());
        Assert.True(command.GetProperty("valuesRevealed").GetBoolean());
        Assert.Equal("rare", Assert.Single(command.GetProperty("parameters").EnumerateArray()).GetProperty("value").GetString());
    }

    [Fact]
    public void Recompile_hint_added_by_an_interceptor_is_in_the_captured_text()
    {
        var run = Runs.Scenario("recompile", new RunOptions { Reveal = true });
        Assert.EndsWith("OPTION (RECOMPILE)", Assert.Single(run.Commands).GetProperty("sql").GetString());
    }

    [Fact]
    public async Task Concurrent_requests_each_report_their_own_endpoint_line()
    {
        var setup = Lab.Require();
        using var server = new TestSocketServer(Guid.NewGuid().ToString("N"));
        var start = LabRun.Prepare(setup, new[] { "serve" }, new RunOptions { Echo = false }, server);
        using var process = Process.Start(start)!;
        try
        {
            var url = ReadListeningUrl(process);
            using var http = new HttpClient { BaseAddress = new Uri(url) };
            var endpoints = new[] { "a", "b", "c", "d", "e" };
            var ct = TestContext.Current.CancellationToken;
            var responses = await Task.WhenAll(Enumerable.Range(0, 50)
                .Select(i => http.GetAsync("/c/" + endpoints[i % 5], ct)));
            Assert.All(responses, r => Assert.True(r.IsSuccessStatusCode));

            Assert.True(server.WaitFor(s => s.OfType("command").Count() >= 50, TimeSpan.FromSeconds(20)));
            var commands = server.OfType("command").ToList();
            Assert.Equal(50, commands.Count);
            foreach (var endpoint in endpoints)
            {
                var mine = commands.Where(c => c.GetProperty("sql").GetString()!.Contains("-- endpoint " + endpoint)).ToList();
                Assert.Equal(10, mine.Count);
                var marker = setup.Markers["endpoint-" + endpoint];
                Assert.All(mine, c =>
                {
                    Assert.Equal(marker.File, TopFrame(c).GetProperty("file").GetString());
                    Assert.Equal(marker.Line, TopFrame(c).GetProperty("line").GetInt32());
                });
            }
        }
        finally
        {
            process.Kill(true);
        }
    }

    [Fact]
    public async Task Killing_the_socket_mid_run_leaves_the_app_working()
    {
        var setup = Lab.Require();
        using var server = new TestSocketServer(Guid.NewGuid().ToString("N"));
        var start = LabRun.Prepare(setup, new[] { "serve" }, new RunOptions { Echo = false }, server);
        using var process = Process.Start(start)!;
        try
        {
            var url = ReadListeningUrl(process);
            using var http = new HttpClient { BaseAddress = new Uri(url) };
            var ct = TestContext.Current.CancellationToken;
            Assert.Equal("1", await http.GetStringAsync("/c/a", ct));
            Assert.True(server.WaitFor(s => s.OfType("command").Any(), TimeSpan.FromSeconds(10)));

            server.DropClients();
            for (var i = 0; i < 20; i++)
                Assert.Equal("1", await http.GetStringAsync("/c/b", ct));
            var output = await http.GetStringAsync("/scenario/sync-query", ct);
            Assert.Equal("sync-query: 10 rows, first Item 1", output.Trim());
            Assert.False(process.HasExited);
        }
        finally
        {
            process.Kill(true);
        }
    }

    internal static string ReadListeningUrl(Process process)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < deadline)
        {
            var line = process.StandardOutput.ReadLine();
            if (line is null)
                throw new InvalidOperationException("QueryLab exited: " + process.StandardError.ReadToEnd());
            if (line.StartsWith("listening: ", StringComparison.Ordinal))
                return line["listening: ".Length..];
        }
        throw new TimeoutException("QueryLab did not start listening.");
    }
}
