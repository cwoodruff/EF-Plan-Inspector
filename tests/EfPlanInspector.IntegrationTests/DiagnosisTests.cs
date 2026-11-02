using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace EfPlanInspector.IntegrationTests;

[Collection("Database state")]
public class DiagnosisTests
{
    private static string Hash(JsonElement command) => command.GetProperty("sqlHash").GetString()!;

    private static string RuntimeValue(string xml) =>
        System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Match(xml, "ParameterRuntimeValue=\"([^\"]*)\"").Groups[1].Value);

    [Fact]
    public async Task Query_hash_matches_across_cached_plan_fresh_compile_and_replay()
    {
        Lab.Require();
        Db.ClearPlanCache();
        using var lab = new LabServer();
        await lab.Scenario("sniffing");
        var command = lab.Command(sql => sql.Contains("SUM("));

        var cached = Assert.Single(lab.Snapshot(Hash(command)).Plans("CachedPlan"));
        var fresh = Assert.Single(lab.Request("compare", Hash(command)).Plans("FreshCompile"));
        var replay = lab.Request("replay", Hash(command));
        Assert.Equal("ok", replay.Status());
        var actual = Assert.Single(replay.Plans("ActualReplay"));

        var hash = cached.GetProperty("queryHash").GetString();
        Assert.Equal(hash, fresh.GetProperty("queryHash").GetString());
        Assert.Equal(hash, actual.GetProperty("queryHash").GetString());

        // The replay ran with the latest value against the plan compiled for the first one.
        Assert.Equal("N'common'", RuntimeValue(actual.Xml()));
        Assert.Equal("N'rare'", PlanJson.CompiledValue(actual.Xml()));
        Assert.Contains("ActualRows=", actual.Xml());
    }

    [Fact]
    public async Task Replay_refuses_dml_even_when_requested_directly()
    {
        Lab.Require();
        var touchedBefore = (int)Db.Scalar("SELECT Touched FROM dbo.Items WHERE Id = 42")!;
        var notesBefore = (int)Db.Scalar("SELECT COUNT(*) FROM dbo.Notes")!;
        using var lab = new LabServer();
        await lab.Scenario("execute-update");
        await lab.Scenario("savechanges-batch");
        var update = lab.Command(sql => sql.StartsWith("UPDATE", StringComparison.Ordinal));
        var insert = lab.Command(sql => sql.Contains("[Notes]"));

        foreach (var command in new[] { update, insert })
        {
            var result = lab.Request("replay", Hash(command));
            Assert.Equal("refused", result.Status());
            Assert.StartsWith("Replay refused", result.GetProperty("message").GetString());
            Assert.Empty(result.Plans());
        }

        Assert.Equal(touchedBefore + 1, (int)Db.Scalar("SELECT Touched FROM dbo.Items WHERE Id = 42")!);
        Assert.Equal(notesBefore + 4, (int)Db.Scalar("SELECT COUNT(*) FROM dbo.Notes")!);
    }

    [Fact]
    public async Task Replay_refuses_a_linq_query_that_is_not_a_single_select()
    {
        using var lab = new LabServer();
        await lab.Scenario("split-query");
        // Raw SQL from ExecuteSqlRaw is not a LINQ query.
        await lab.Scenario("failing-command");
        var raw = lab.Command(sql => sql.Contains("DoesNotExist"));
        Assert.Equal("refused", lab.Request("replay", Hash(raw)).Status());
    }

    [Fact]
    public async Task History_lists_query_store_plans_forced_plans_and_hints()
    {
        using var lab = new LabServer();
        await lab.Scenario("recompile");
        var command = lab.Command(sql => sql.Contains("OPTION (RECOMPILE)"));
        lab.Snapshot(Hash(command));

        var first = lab.Request("history", Hash(command));
        Assert.Equal("ok", first.Status());
        var history = first.GetProperty("history");
        Assert.Equal("READ_WRITE", history.GetProperty("state").GetString());
        var plan = history.GetProperty("plans").EnumerateArray().First();
        var planId = plan.GetProperty("planId").GetInt64();
        var queryId = plan.GetProperty("queryId").GetInt64();
        Assert.True(plan.GetProperty("countExecutions").GetInt64() >= 1);
        Assert.NotEmpty(history.GetProperty("intervals").EnumerateArray());

        try
        {
            Db.Execute($"EXEC sys.sp_query_store_force_plan @query_id = {queryId}, @plan_id = {planId};");
            var forcedHistory = lab.Request("history", Hash(command)).GetProperty("history");
            var forced = forcedHistory.GetProperty("plans").EnumerateArray().Single(p => p.GetProperty("planId").GetInt64() == planId);
            Assert.True(forced.GetProperty("isForced").GetBoolean());
        }
        finally
        {
            Db.Execute($"EXEC sys.sp_query_store_unforce_plan @query_id = {queryId}, @plan_id = {planId};");
        }

        // SQL Server doesn't apply hints to a query with a forced plan, so hints are checked after unforcing.
        try
        {
            Db.Execute($"EXEC sys.sp_query_store_set_hints @query_id = {queryId}, @query_hints = N'OPTION (MAXDOP 1)';");
            var hinted = lab.Request("history", Hash(command)).GetProperty("history");
            var hint = Assert.Single(hinted.GetProperty("hints").EnumerateArray());
            Assert.Contains("MAXDOP 1", hint.GetProperty("text").GetString());
            Assert.All(hinted.GetProperty("plans").EnumerateArray(), p => Assert.False(p.GetProperty("isForced").GetBoolean()));
        }
        finally
        {
            Db.Execute($"EXEC sys.sp_query_store_clear_hints @query_id = {queryId};");
        }
    }

    [Fact]
    public async Task Tables_lists_indexes_statistics_and_row_counts_for_the_plan()
    {
        using var lab = new LabServer();
        await lab.Scenario("sync-query");
        var command = lab.Command(sql => sql.Contains("ORDER BY [i].[Id]") && !sql.Contains("SUM("));
        var result = lab.Request("tables", Hash(command));

        Assert.Equal("ok", result.Status());
        var items = result.GetProperty("tables").EnumerateArray().Single(t => t.GetProperty("name").GetString() == "Items");
        Assert.Equal("dbo", items.GetProperty("schema").GetString());
        Assert.Equal(300_000, items.GetProperty("rowCount").GetInt64());
        Assert.Equal(JsonValueKind.Null, items.GetProperty("error").ValueKind);
        var indexes = items.GetProperty("indexes").EnumerateArray().ToList();
        var category = indexes.Single(i => i.GetProperty("name").GetString() == "IX_Items_Category");
        Assert.Equal("Category", category.GetProperty("keyColumns").GetString());
        Assert.Contains(indexes, i => i.GetProperty("isPrimaryKey").GetBoolean());
        var stats = items.GetProperty("statistics").EnumerateArray().ToList();
        Assert.Contains(stats, s => s.GetProperty("name").GetString() == "IX_Items_Category" && s.GetProperty("rows").GetInt64() == 300_000);
        Assert.All(stats, s => Assert.True(s.TryGetProperty("modificationCounter", out _)));
    }
}
