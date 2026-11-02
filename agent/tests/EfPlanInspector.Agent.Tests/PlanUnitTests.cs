using System.Xml;
using EfPlanInspector.Agent.Plans;

namespace EfPlanInspector.Agent.Tests;

public class HostGuardTests
{
    private static readonly string[] None = Array.Empty<string>();

    [Theory]
    [InlineData("localhost")]
    [InlineData("localhost,1433")]
    [InlineData("tcp:localhost,1433")]
    [InlineData("TCP:LOCALHOST,1433")]
    [InlineData("127.0.0.1")]
    [InlineData("127.0.0.1,14330")]
    [InlineData("::1")]
    [InlineData("[::1],1433")]
    [InlineData("(local)")]
    [InlineData(".")]
    [InlineData(@".\SQLEXPRESS")]
    [InlineData(@"localhost\SQLEXPRESS")]
    [InlineData(@"np:\\.\pipe\sql\query")]
    [InlineData(@"(localdb)\MSSQLLocalDB")]
    public void Local_names_are_allowed(string dataSource)
    {
        Assert.True(HostGuard.IsAllowed(dataSource, None), HostGuard.HostOf(dataSource));
    }

    [Theory]
    [InlineData("db.example.com")]
    [InlineData("tcp:db.example.com,1433")]
    [InlineData("10.0.0.5,1433")]
    [InlineData("localhost.evil.com")]
    [InlineData("")]
    [InlineData(null)]
    public void Remote_names_are_refused(string? dataSource)
    {
        Assert.False(HostGuard.IsAllowed(dataSource, None));
    }

    [Fact]
    public void Allowed_hosts_open_remote_names()
    {
        var allowed = new[] { "db.example.com", "10.0.0.5" };
        Assert.True(HostGuard.IsAllowed("tcp:DB.example.com,1433", allowed));
        Assert.True(HostGuard.IsAllowed(@"10.0.0.5\INST", allowed));
        Assert.False(HostGuard.IsAllowed("db2.example.com", allowed));
    }

    [Theory]
    [InlineData("tcp:localhost,1433", "localhost")]
    [InlineData(@"server\instance", "server")]
    [InlineData("[fe80::1],1433", "fe80::1")]
    [InlineData("fe80::1", "fe80::1")]
    public void Host_of_strips_protocol_port_and_instance(string dataSource, string host)
    {
        Assert.Equal(host, HostGuard.HostOf(dataSource));
    }
}

public class LiteralWriterTests
{
    [Theory]
    [InlineData(null, "int", "NULL")]
    [InlineData(42, "int", "42")]
    [InlineData(-9_000_000_000L, "bigint", "-9000000000")]
    [InlineData(true, "bit", "1")]
    [InlineData(false, "bit", "0")]
    [InlineData("rare", "nvarchar(20)", "N'rare'")]
    [InlineData("it's", "nvarchar(20)", "N'it''s'")]
    [InlineData("''", "nvarchar(20)", "N''''''")]
    [InlineData("O'Neil", "varchar(50)", "'O''Neil'")]
    [InlineData("", "nvarchar(max)", "N''")]
    public void Writes_simple_values(object? value, string type, string expected)
    {
        Assert.Equal(expected, LiteralWriter.Write(value, type));
    }

    [Fact]
    public void Writes_db_null_as_null() => Assert.Equal("NULL", LiteralWriter.Write(DBNull.Value, "nvarchar(10)"));

    [Fact]
    public void Writes_decimal_invariantly() => Assert.Equal("1234.50", LiteralWriter.Write(1234.50m, "decimal(10, 2)"));

    [Fact]
    public void Writes_datetime2() =>
        Assert.Equal("CAST('2026-11-01T12:30:45.1234567' AS datetime2(7))",
            LiteralWriter.Write(new DateTime(2026, 11, 1, 12, 30, 45).AddTicks(1234567), "datetime2(7)"));

    [Fact]
    public void Writes_datetimeoffset() =>
        Assert.Equal("CAST('2026-11-01T12:30:45.0000000-05:00' AS datetimeoffset(7))",
            LiteralWriter.Write(new DateTimeOffset(2026, 11, 1, 12, 30, 45, TimeSpan.FromHours(-5)), "datetimeoffset(7)"));

    [Fact]
    public void Writes_uniqueidentifier() =>
        Assert.Equal("'0f8fad5b-d9cb-469f-a165-70867728950e'", LiteralWriter.Write(Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e"), "uniqueidentifier"));

    [Fact]
    public void Writes_varbinary() => Assert.Equal("0x00FF7A", LiteralWriter.Write(new byte[] { 0, 255, 0x7A }, "varbinary(10)"));

    [Fact]
    public void Writes_empty_varbinary() => Assert.Equal("0x", LiteralWriter.Write(Array.Empty<byte>(), "varbinary(max)"));

    [Fact]
    public void Writes_float_without_losing_precision() => Assert.Equal("CAST(0.1E0 AS float)", LiteralWriter.Write(0.1d, "float"));

    [Fact]
    public void Embedded_quotes_cannot_break_out()
    {
        var literal = LiteralWriter.Write("x'; DROP TABLE dbo.Items; --", "nvarchar(100)");
        Assert.Equal("N'x''; DROP TABLE dbo.Items; --'", literal);
    }

    [Fact]
    public void Unknown_types_are_refused() => Assert.Throws<NotSupportedException>(() => LiteralWriter.Write(new object(), "sql_variant"));
}

public class ReadOnlyClassifierTests
{
    [Theory]
    [InlineData("SELECT [i].[Id] FROM [Items] AS [i] WHERE [i].[Category] = @cat")]
    [InlineData("WITH c AS (SELECT Id FROM Items) SELECT * FROM c")]
    [InlineData("  select 1;")]
    [InlineData("-- tag\nSELECT 1")]
    [InlineData("SELECT N'INSERT INTO x' AS s FROM Items")]
    [InlineData("SELECT [Update] FROM [Delete]")]
    [InlineData("SELECT 1 /* UPDATE t SET x = 1 */")]
    [InlineData("SELECT \"into\" FROM Items")]
    [InlineData("SELECT 'it''s; UPDATE' FROM Items")]
    public void Allows_read_only_single_selects(string sql)
    {
        var verdict = ReadOnlyClassifier.Classify(sql, "LinqQuery");
        Assert.True(verdict.Allowed, verdict.Reason);
    }

    [Theory]
    [InlineData("SELECT * INTO #t FROM Items")]
    [InlineData("WITH c AS (SELECT Id FROM Items) UPDATE c SET Touched = 1")]
    [InlineData("WITH c AS (SELECT Id FROM Items) DELETE FROM c")]
    [InlineData("UPDATE Items SET Touched = 1")]
    [InlineData("INSERT INTO Notes (Text) VALUES (N'x')")]
    [InlineData("MERGE Notes AS t USING (SELECT 1 AS Id) AS s ON t.Id = s.Id WHEN MATCHED THEN DELETE;")]
    [InlineData("SELECT 1; DELETE FROM Items")]
    [InlineData("SELECT 1; SELECT 2")]
    [InlineData("EXEC sp_who")]
    [InlineData("DECLARE @x int = 1; SELECT @x")]
    [InlineData("SELECT 'unterminated")]
    [InlineData("SELECT 1 /* unterminated")]
    [InlineData("SELECT [unterminated")]
    [InlineData("/* /* nested */ SELECT 1")]
    [InlineData("SELECT * FROM OPENROWSET('x', 'y', 'z')")]
    public void Refuses_anything_that_might_write_or_is_unclear(string sql)
    {
        Assert.False(ReadOnlyClassifier.Classify(sql, "LinqQuery").Allowed, sql);
    }

    [Theory]
    [InlineData("SaveChanges")]
    [InlineData("ExecuteSqlRaw")]
    [InlineData("FromSqlQuery")]
    [InlineData("Unknown")]
    public void Refuses_commands_that_are_not_linq_queries(string source)
    {
        Assert.False(ReadOnlyClassifier.Classify("SELECT 1", source).Allowed);
    }
}

public class SqlTypeNameTests
{
    private static CapturedParameter P(string provider, int size = 0, byte precision = 0, byte scale = 0, object? value = null, string name = "@p") =>
        new() { Name = name, ProviderType = provider, Size = size, Precision = precision, Scale = scale, Value = value, DbType = "Object" };

    [Theory]
    [InlineData("NVarChar", 20, "nvarchar(20)")]
    [InlineData("NVarChar", 0, "nvarchar(4000)")]
    [InlineData("NVarChar", -1, "nvarchar(max)")]
    [InlineData("VarChar", 9000, "varchar(max)")]
    [InlineData("Int", 0, "int")]
    [InlineData("BigInt", 0, "bigint")]
    [InlineData("Bit", 0, "bit")]
    [InlineData("UniqueIdentifier", 0, "uniqueidentifier")]
    [InlineData("VarBinary", 16, "varbinary(16)")]
    public void Declares_sized_types(string provider, int size, string expected)
    {
        Assert.Equal(expected, SqlTypeNames.Declare(P(provider, size)));
    }

    [Fact]
    public void Declares_decimal_from_precision_or_value()
    {
        Assert.Equal("decimal(10, 2)", SqlTypeNames.Declare(P("Decimal", precision: 10, scale: 2)));
        Assert.Equal("decimal(38, 3)", SqlTypeNames.Declare(P("Decimal", value: 1.234m)));
    }

    [Fact]
    public void Declares_temporal_scale()
    {
        Assert.Equal("datetime2(3)", SqlTypeNames.Declare(P("DateTime2", scale: 3)));
        Assert.Equal("datetime2(7)", SqlTypeNames.Declare(P("DateTime2")));
        Assert.Equal("datetimeoffset(7)", SqlTypeNames.Declare(P("DateTimeOffset")));
    }

    [Fact]
    public void Refuses_table_valued_and_unknown_types()
    {
        Assert.Null(SqlTypeNames.Declare(P("Structured")));
        Assert.Null(SqlTypeNames.Declare(P("Udt")));
    }

    [Theory]
    [InlineData("@category", true)]
    [InlineData("@__category_0", true)]
    [InlineData("@p0", true)]
    [InlineData("category", false)]
    [InlineData("@x int; DROP TABLE t; --", false)]
    [InlineData("@a b", false)]
    public void Validates_parameter_names(string name, bool safe)
    {
        Assert.Equal(safe, SqlTypeNames.IsSafeName(name));
    }
}

public class PlanXmlTests
{
    private const string Plan = """
        <ShowPlanXML xmlns="http://schemas.microsoft.com/sqlserver/2004/07/showplan" Version="1.599">
          <BatchSequence><Batch><Statements>
            <StmtSimple StatementText="EXEC #x" StatementType="EXECUTE PROC" />
            <StmtSimple StatementText="SELECT 1" StatementType="SELECT" QueryHash="0x3D6AA9E29DE55BC8" QueryPlanHash="0x1">
              <QueryPlan><RelOp><IndexScan>
                <Object Database="[EfInspectorTest]" Schema="[dbo]" Table="[Items]" Index="[PK_Items]" />
                <Object Database="[tempdb]" Schema="[dbo]" Table="[#temp]" />
              </IndexScan></RelOp></QueryPlan>
            </StmtSimple>
          </Statements></Batch></BatchSequence>
        </ShowPlanXML>
        """;

    [Fact]
    public void Reads_statements_and_skips_the_wrapper()
    {
        Assert.Equal(2, PlanXml.Statements(Plan).Count);
        Assert.Equal(new[] { "0x3D6AA9E29DE55BC8" }, PlanXml.QueryHashes(Plan));
    }

    [Fact]
    public void Reads_user_tables_only()
    {
        var table = Assert.Single(PlanXml.Tables(Plan));
        Assert.Equal(new PlanXml.TableRef("EfInspectorTest", "dbo", "Items"), table);
    }

    [Fact]
    public void Refuses_a_dtd()
    {
        const string evil = """
            <?xml version="1.0"?>
            <!DOCTYPE x [<!ENTITY e SYSTEM "file:///etc/passwd">]>
            <ShowPlanXML xmlns="http://schemas.microsoft.com/sqlserver/2004/07/showplan">&e;</ShowPlanXML>
            """;
        Assert.Throws<XmlException>(() => PlanXml.Statements(evil));
    }
}
