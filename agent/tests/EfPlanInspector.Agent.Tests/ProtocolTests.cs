using System.Text;
using System.Text.Json;
using EfPlanInspector.Agent;

namespace EfPlanInspector.Agent.Tests;

public class ProtocolTests
{
    internal static CapturedCommand Sample(string sql = "SELECT 1", bool logParameterValues = false) => new()
    {
        CommandId = Guid.Parse("4f1c2a7e-0d3b-4c55-9a51-1f2e3d4c5b6a"),
        ConnectionId = Guid.Parse("9b8a7c6d-5e4f-4321-8765-0fedcba98765"),
        Sql = sql,
        SqlHash = SqlHash.Of(sql),
        CommandType = "Text",
        ExecuteMethod = "ExecuteReader",
        IsAsync = true,
        Source = "LinqQuery",
        Provider = "Microsoft.Data.SqlClient.SqlConnection",
        DataSource = "localhost,1433",
        Database = "EfInspectorTest",
        StartedAt = new DateTimeOffset(2026, 11, 1, 12, 0, 0, TimeSpan.Zero),
        DurationMs = 1.25,
        LogParameterValues = logParameterValues,
        Parameters = new[]
        {
            new CapturedParameter
            {
                Name = "@category", DbType = "String", ProviderType = "NVarChar", Size = 20,
                Direction = "Input", IsNullable = false, Value = "rare",
            },
            new CapturedParameter { Name = "@p1", DbType = "Int32", ProviderType = "Int", Direction = "Input", Value = DBNull.Value },
        },
        Frames = new[] { new UserFrame("QueryLab.Scenarios.SyncQuery", "/work/QueryLab/Scenarios.cs", 51, 9) },
        CallSiteSource = "CommandExecuting",
    };

    private static JsonElement Parse(byte[] line)
    {
        Assert.Equal((byte)'\n', line[^1]);
        Assert.DoesNotContain((byte)'\n', line[..^1]);
        return JsonDocument.Parse(line).RootElement;
    }

    [Fact]
    public void Masks_values_by_default()
    {
        var json = Parse(Protocol.Command(Sample(), revealValues: false));
        Assert.False(json.GetProperty("valuesRevealed").GetBoolean());
        foreach (var p in json.GetProperty("parameters").EnumerateArray())
        {
            Assert.True(p.GetProperty("masked").GetBoolean());
            Assert.False(p.TryGetProperty("value", out _));
        }
        Assert.DoesNotContain("rare", Encoding.UTF8.GetString(Protocol.Command(Sample(), false)));
        var first = json.GetProperty("parameters")[0];
        Assert.Equal("@category", first.GetProperty("name").GetString());
        Assert.Equal("NVarChar", first.GetProperty("providerType").GetString());
        Assert.Equal(20, first.GetProperty("size").GetInt32());
    }

    [Fact]
    public void Reveals_values_when_asked()
    {
        var json = Parse(Protocol.Command(Sample(), revealValues: true));
        Assert.True(json.GetProperty("valuesRevealed").GetBoolean());
        var parameters = json.GetProperty("parameters");
        Assert.Equal("rare", parameters[0].GetProperty("value").GetString());
        Assert.False(parameters[0].TryGetProperty("masked", out _));
        Assert.Equal(JsonValueKind.Null, parameters[1].GetProperty("value").ValueKind);
        Assert.True(parameters[1].GetProperty("isNull").GetBoolean());
    }

    [Fact]
    public void Carries_large_sql_intact()
    {
        var sql = "SELECT " + string.Join(", ", Enumerable.Range(0, 120_000).Select(i => "c" + i)) + " FROM t";
        var json = Parse(Protocol.Command(Sample(sql), false));
        Assert.Equal(sql, json.GetProperty("sql").GetString());
        Assert.Equal(SqlHash.Of(sql), json.GetProperty("sqlHash").GetString());
    }

    [Theory]
    [InlineData("SELECT N'it''s' AS [a\"b] -- \\ path")]
    [InlineData("SELECT 1\r\nFROM t\twhere x = '\u0000'")]
    [InlineData("SELECT N'</script><script>alert(1)</script>'")]
    [InlineData("SELECT N'\u2028\u2029 \u00e9\u4e2d\U0001F600'")]
    public void Escapes_unusual_characters(string sql)
    {
        var json = Parse(Protocol.Command(Sample(sql), false));
        Assert.Equal(sql, json.GetProperty("sql").GetString());
    }

    [Fact]
    public void Replaces_lone_surrogates_instead_of_failing()
    {
        var sql = "SELECT N'\ud800x'";
        var json = Parse(Protocol.Command(Sample(sql), false));
        Assert.Equal("SELECT N'�x'", json.GetProperty("sql").GetString());
    }

    [Fact]
    public void Sql_hash_is_stable_and_exact()
    {
        Assert.Equal("e004ebd5b5532a4b", SqlHash.Of("SELECT 1"));
        Assert.NotEqual(SqlHash.Of("SELECT 1"), SqlHash.Of("SELECT  1"));
    }

    [Fact]
    public void Formats_values_invariantly()
    {
        Assert.Equal("1.5", ValueText.Format(1.5m));
        Assert.Equal("true", ValueText.Format(true));
        Assert.Equal("0x00FF10", ValueText.Format(new byte[] { 0, 255, 16 }));
        Assert.Equal("2026-11-01T12:00:00.0000000", ValueText.Format(new DateTime(2026, 11, 1, 12, 0, 0)));
        Assert.Null(ValueText.Format(DBNull.Value));
        Assert.Equal(ValueText.MaxChars, ValueText.Format(new string('x', 10_000))!.Length);
    }
}
