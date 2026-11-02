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
        ["disabled.ndjson"] = () => Protocol.Disabled("System.InvalidOperationException: Operation is not valid in CallSiteResolver.Capture"),
    };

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
