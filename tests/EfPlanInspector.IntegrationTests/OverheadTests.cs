using System.Globalization;
using System.Text.RegularExpressions;

namespace EfPlanInspector.IntegrationTests;

/// <summary>
/// Overhead report: a tight loop of one simple query with and without the agent. It reports numbers rather
/// than judging them, except that more than 5 ms per query is a failure. Results go to docs/overhead.md by hand.
/// </summary>
[Collection("Database state")]
public class OverheadTests
{
    private const int Queries = 5000;
    private const double LimitMs = 5.0;

    private static (double Sync, double Async) Measure(Lab.Setup setup, string framework, bool withAgent)
    {
        var run = LabRun.Start(setup, new[] { "bench", Queries.ToString(CultureInfo.InvariantCulture) },
            new RunOptions { Framework = framework, WithAgent = withAgent, Echo = false }, TimeSpan.FromMinutes(5));
        Assert.Equal(0, run.ExitCode);
        var match = Regex.Match(run.Output, @"sync (?<sync>[\d.]+) ms/query, async (?<async>[\d.]+) ms/query");
        Assert.True(match.Success, run.Output + run.Error);
        if (withAgent)
            Assert.True(run.Commands.Count() >= 2 * Queries, "The agent must have captured every query.");
        return (double.Parse(match.Groups["sync"].Value, CultureInfo.InvariantCulture), double.Parse(match.Groups["async"].Value, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("net8.0")]
    [InlineData("net10.0")]
    public void Agent_overhead_per_query_stays_under_five_milliseconds(string framework)
    {
        var setup = Lab.Require();
        // Alternate runs so drift on the machine affects both sides alike; keep the best of three each.
        var without = new List<(double Sync, double Async)>();
        var with = new List<(double Sync, double Async)>();
        for (var i = 0; i < 3; i++)
        {
            without.Add(Measure(setup, framework, withAgent: false));
            with.Add(Measure(setup, framework, withAgent: true));
        }
        var baseSync = without.Min(r => r.Sync);
        var baseAsync = without.Min(r => r.Async);
        var agentSync = with.Min(r => r.Sync);
        var agentAsync = with.Min(r => r.Async);

        var report = string.Create(CultureInfo.InvariantCulture,
            $"overhead {framework}: sync {baseSync:F4} -> {agentSync:F4} ms/query (+{agentSync - baseSync:F4}), async {baseAsync:F4} -> {agentAsync:F4} ms/query (+{agentAsync - baseAsync:F4})");
        TestContext.Current.SendDiagnosticMessage(report);
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "efpi-overhead.txt"), report + Environment.NewLine);

        Assert.True(agentSync - baseSync < LimitMs, report);
        Assert.True(agentAsync - baseAsync < LimitMs, report);
    }
}
