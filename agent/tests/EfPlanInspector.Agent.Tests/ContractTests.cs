using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using EfPlanInspector.Agent;

namespace EfPlanInspector.Agent.Tests;

/// <summary>
/// The agent's half of the wire contract. The plugin's tests read the same files, so neither side can drift.
/// Set EFPI_WRITE_FIXTURES=1 to rewrite the agent-written fixtures after a deliberate protocol change.
/// </summary>
public class ContractTests
{
    internal static string FixtureDir
    {
        get
        {
            var dir = AppContext.BaseDirectory;
            while (dir is not null && !Directory.Exists(Path.Combine(dir, "docs", "protocol-fixtures")))
                dir = Path.GetDirectoryName(dir);
            return Path.Combine(dir ?? throw new DirectoryNotFoundException("docs/protocol-fixtures"), "docs", "protocol-fixtures");
        }
    }

    public static TheoryData<string> AgentFixtures => new(AgentWritten.Keys);

    private static readonly Dictionary<string, Func<byte[]>> AgentWritten = new()
    {
        ["hello.ndjson"] = () => Protocol.Hello("0123456789abcdef", 4242, "QueryLab", ".NET 10.0.13",
            new DateTimeOffset(2026, 11, 1, 12, 0, 0, TimeSpan.Zero)),
        ["command-masked.ndjson"] = () => Protocol.Command(ProtocolTests.Sample(), revealValues: false),
        ["command-revealed.ndjson"] = () => Protocol.Command(ProtocolTests.Sample(logParameterValues: true), revealValues: true),
        ["command-error.ndjson"] = () =>
        {
            var command = ProtocolTests.Sample("SELECT Missing FROM dbo.DoesNotExist");
            command.ExecuteMethod = "ExecuteNonQuery";
            command.Frames = Array.Empty<UserFrame>();
            command.CallSiteSource = "None";
            command.RecordsAffected = null;
            command.Error = new CapturedError
            {
                Type = "Microsoft.Data.SqlClient.SqlException",
                Message = "Invalid object name 'dbo.DoesNotExist'.",
                Number = 208,
            };
            return Protocol.Command(command, revealValues: false);
        },
        ["rows.ndjson"] = () => Protocol.Rows(Guid.Parse("4f1c2a7e-0d3b-4c55-9a51-1f2e3d4c5b6a"), 38),
        ["dropped.ndjson"] = () => Protocol.Dropped(12),
        ["snapshot.ndjson"] = () => Protocol.Snapshot("e004ebd5b5532a4b", SampleResult()),
        ["response-permission.ndjson"] = () => Protocol.Response(7, "compare", "e004ebd5b5532a4b", new Agent.Plans.PlanResult
        {
            Status = Agent.Plans.PlanStatus.Permission,
            Message = Agent.Plans.Messages.NothingPermitted,
        }),
        ["disabled.ndjson"] = () => Protocol.Disabled("System.InvalidOperationException: Operation is not valid in CallSiteResolver.Capture"),
    };

    private static Agent.Plans.PlanResult SampleResult()
    {
        var result = new Agent.Plans.PlanResult
        {
            Permissions = new Agent.Plans.Permissions
            {
                ViewServerPerformanceState = true, ViewServerState = true, ViewDatabaseState = true, Showplan = true,
                AlterScopedConfiguration = true, LastQueryPlanStats = false, ProductVersion = "17.0.4075.5", Database = "EfInspectorTest",
            },
        };
        result.Notes.Add(Agent.Plans.Messages.LastQueryPlanStatsOff);
        result.Plans.Add(new Agent.Plans.PlanEntry
        {
            Label = Agent.Plans.PlanLabels.CachedPlan,
            QueryHash = "0x3D6AA9E29DE55BC8",
            QueryPlanHash = "0x8C1F1D6C1E0A2B3C",
            StatementText = "SELECT 1",
            Xml = "<ShowPlanXML xmlns=\"http://schemas.microsoft.com/sqlserver/2004/07/showplan\" Version=\"1.599\"><BatchSequence/></ShowPlanXML>",
            Stats = new Agent.Plans.PlanStats
            {
                ExecutionCount = 2, TotalWorkerTimeUs = 1500, TotalElapsedTimeUs = 2100, TotalLogicalReads = 44, TotalLogicalWrites = 0,
                TotalPhysicalReads = 0, TotalRows = 20, LastWorkerTimeUs = 700, LastElapsedTimeUs = 900, LastLogicalReads = 22, LastRows = 10,
                MinElapsedTimeUs = 900, MaxElapsedTimeUs = 1200, CreationTime = new DateTime(2026, 11, 1, 12, 0, 0),
                LastExecutionTime = new DateTime(2026, 11, 1, 12, 0, 5), PlanGeneration = 1, SetOptions = 251,
            },
        });
        result.Plans.Add(new Agent.Plans.PlanEntry
        {
            Label = Agent.Plans.PlanLabels.QueryStorePlan,
            QueryHash = "0x3D6AA9E29DE55BC8",
            Xml = "<ShowPlanXML/>",
            QueryStore = new Agent.Plans.QueryStoreInfo
            {
                QueryId = 12, PlanId = 34, IsForced = true, ForceFailureCount = 0, PlanType = "Compiled Plan",
                FirstCompile = new DateTimeOffset(2026, 11, 1, 11, 0, 0, TimeSpan.Zero), LastExecution = new DateTimeOffset(2026, 11, 1, 12, 0, 0, TimeSpan.Zero),
                CountCompiles = 3, IsVariant = false, CountExecutions = 9, AvgDurationUs = 120.5, AvgCpuUs = 80.25, AvgLogicalReads = 22, AvgRows = 10,
                QueryText = "SELECT 1",
            },
        });
        return result;
    }

    [Fact]
    public void Agent_reads_the_plugin_request()
    {
        var line = File.ReadAllLines(Path.Combine(FixtureDir, "request.ndjson")).Single(l => l.Length > 0);
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        Assert.Equal("request", root.GetProperty("type").GetString());
        Assert.Equal(7, root.GetProperty("requestId").GetInt64());
        Assert.Equal("compare", root.GetProperty("kind").GetString());
        Assert.Equal("e004ebd5b5532a4b", root.GetProperty("sqlHash").GetString());
    }

    [Theory]
    [MemberData(nameof(AgentFixtures))]
    public void Agent_writes_what_the_fixture_says(string file)
    {
        var path = Path.Combine(FixtureDir, file);
        var written = Encoding.UTF8.GetString(AgentWritten[file]());
        if (Environment.GetEnvironmentVariable("EFPI_WRITE_FIXTURES") == "1")
            File.WriteAllText(path, written);

        var expected = File.ReadAllText(path);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(written)),
            $"{file} differs.\nExpected: {expected}\nActual:   {written}");
    }

    [Fact]
    public void Agent_reads_the_plugin_welcome()
    {
        var line = File.ReadAllLines(Path.Combine(FixtureDir, "welcome.ndjson")).Single(l => l.Length > 0);
        using var doc = JsonDocument.Parse(line);
        Assert.Equal("welcome", doc.RootElement.GetProperty("type").GetString());
        Assert.Equal(Protocol.Version, doc.RootElement.GetProperty("protocol").GetInt32());
    }
}
