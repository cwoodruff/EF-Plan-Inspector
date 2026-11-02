using System.Data;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using EfPlanInspector.Agent;
using EfPlanInspector.Agent.Plans;
using Microsoft.Data.SqlClient;

namespace EfPlanInspector.IntegrationTests;

/// <summary>A login with read and write access to EfInspectorTest and nothing else. Dropped on dispose.</summary>
public sealed class LowPrivilegeLogin : IDisposable
{
    public string Name { get; } = "efpi_lowpriv_" + Guid.NewGuid().ToString("N")[..8];
    private readonly string _password = "Efpi!" + Guid.NewGuid().ToString("N") + "aA1";

    public LowPrivilegeLogin()
    {
        Db.Execute($"CREATE LOGIN [{Name}] WITH PASSWORD = N'{_password}', CHECK_POLICY = OFF, DEFAULT_DATABASE = [{Lab.Database}];");
        Db.Execute($"CREATE USER [{Name}] FOR LOGIN [{Name}]; ALTER ROLE db_datareader ADD MEMBER [{Name}]; ALTER ROLE db_datawriter ADD MEMBER [{Name}];");
    }

    public string ConnectionString => new SqlConnectionStringBuilder(Lab.ConnectionString())
    {
        UserID = Name,
        Password = _password,
        IntegratedSecurity = false,
    }.ConnectionString;

    public void Dispose()
    {
        SqlConnection.ClearAllPools();
        try
        {
            Db.Execute($"DROP USER IF EXISTS [{Name}];");
            Db.Execute($"""
                DECLARE @kill nvarchar(max) = N'';
                SELECT @kill += N'KILL ' + CAST(session_id AS nvarchar(10)) + N';' FROM sys.dm_exec_sessions WHERE login_name = N'{Name}';
                EXEC (@kill);
                DROP LOGIN [{Name}];
                """);
        }
        catch (SqlException)
        {
            // Left for the next run; the name is unique.
        }
    }
}

[Collection("Database state")]
public class PlanTests
{
    private static bool IsSyncQuery(string sql) => sql.Contains("ORDER BY [i].[Id]") && sql.Contains("[i].[Category] = @") && !sql.Contains("SUM(");

    private static string Hash(JsonElement command) => command.GetProperty("sqlHash").GetString()!;

    private static string? ShowplanHash(string sql, Action<SqlCommand>? parameters = null)
    {
        using var connection = Db.Open();
        using (var on = new SqlCommand("SET SHOWPLAN_XML ON", connection))
            on.ExecuteNonQuery();
        using var command = new SqlCommand(sql, connection);
        parameters?.Invoke(command);
        var plan = Db.Plans(command).Single();
        return Regex.Match(plan, "QueryHash=\"([^\"]+)\"").Groups[1].Value;
    }

    // Fact 9: SHOWPLAN_XML with a parameterized command returns no plan documents.
    [Fact]
    public void Characterization_showplan_returns_no_plan_for_a_parameterized_command()
    {
        Lab.Require();
        using var connection = Db.Open();
        using (var on = new SqlCommand("SET SHOWPLAN_XML ON", connection))
            on.ExecuteNonQuery();
        using var command = new SqlCommand("SELECT COUNT(*) FROM dbo.Items WHERE Category = @cat", connection);
        command.Parameters.Add("@cat", SqlDbType.NVarChar, 20).Value = "rare";
        Assert.Empty(Db.Plans(command));
    }

    // Fact 10: SHOWPLAN_XML with a text EXEC sp_executesql returns only an EXECUTE PROC stub with no operators.
    [Fact]
    public void Characterization_showplan_of_text_sp_executesql_is_a_stub()
    {
        Lab.Require();
        using var connection = Db.Open();
        using (var on = new SqlCommand("SET SHOWPLAN_XML ON", connection))
            on.ExecuteNonQuery();
        using var command = new SqlCommand("EXEC sp_executesql N'SELECT COUNT(*) FROM dbo.Items WHERE Category = @cat', N'@cat nvarchar(20)', @cat = N'rare'", connection);
        var plan = Assert.Single(Db.Plans(command));
        Assert.Contains("StatementType=\"EXECUTE PROC\"", plan);
        Assert.DoesNotContain("<RelOp", plan);
    }

    [Fact]
    public async Task Parameterized_command_finds_its_cached_plan()
    {
        using var lab = new LabServer();
        Assert.StartsWith("sync-query: 10 rows", await lab.Scenario("sync-query"));
        var command = lab.Command(IsSyncQuery);
        var result = lab.Snapshot(Hash(command));

        Assert.Equal("ok", result.Status());
        var cached = Assert.Single(result.Plans("CachedPlan"));
        Assert.True(cached.GetProperty("stats").GetProperty("executionCount").GetInt64() >= 1);
        Assert.Contains(cached.GetProperty("statementText").GetString()!.Trim(), command.GetProperty("sql").GetString());
        Assert.Contains("<ShowPlanXML", cached.Xml());
        Assert.Contains("@category", cached.Xml(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Command_without_parameters_finds_its_cached_plan_by_hash()
    {
        using var lab = new LabServer();
        Assert.Equal("no-parameters: 4", await lab.Scenario("no-parameters"));
        var command = lab.Command(sql => sql.Contains("[i].[Price] < "));
        Assert.Equal(0, command.GetProperty("parameters").GetArrayLength());
        var result = lab.Snapshot(Hash(command));

        Assert.Equal("ok", result.Status());
        var cached = Assert.Single(result.Plans("CachedPlan"));
        Assert.Equal(ShowplanHash(command.GetProperty("sql").GetString()!), cached.GetProperty("queryHash").GetString());
        Assert.True(cached.GetProperty("stats").GetProperty("executionCount").GetInt64() >= 1);
    }

    [Fact]
    public async Task Auto_parameterized_command_finds_the_plan_sql_server_parameterized()
    {
        using var lab = new LabServer();
        Assert.Equal("auto-parameterized: Item 5", await lab.Scenario("auto-parameterized"));
        var command = lab.Command(sql => sql.Contains("WHERE [i].[Id] = 5"));
        var result = lab.Snapshot(Hash(command));

        Assert.Equal("ok", result.Status());
        var cached = result.Plans("CachedPlan").First();
        // SQL Server replaced the constant with its own parameter, so the cached text no longer matches the command.
        Assert.Contains("@1", cached.GetProperty("statementText").GetString());
        Assert.Equal(ShowplanHash(command.GetProperty("sql").GetString()!), cached.GetProperty("queryHash").GetString());
    }

    [Fact]
    public async Task Sniffing_cached_plan_is_compiled_for_rare_while_a_fresh_compile_for_common_scans()
    {
        Lab.Require();
        Db.ClearPlanCache();
        using var lab = new LabServer();
        var output = await lab.Scenario("sniffing");
        Assert.Contains("sniffing rare: 64.90", output);
        Assert.Contains("sniffing common:", output);

        var command = lab.Command(sql => sql.Contains("SUM("));
        var runtime = command.GetProperty("parameters")[0].GetProperty("value").GetString();
        Assert.Equal("common", runtime);

        var cached = Assert.Single(lab.Snapshot(Hash(command)).Plans("CachedPlan"));
        Assert.Equal("N'rare'", PlanJson.CompiledValue(cached.Xml()));
        Assert.Contains("PhysicalOp=\"Index Seek\"", cached.Xml());
        Assert.Contains("Lookup=\"1\"", cached.Xml());

        var compare = lab.Request("compare", Hash(command));
        var fresh = Assert.Single(compare.Plans("FreshCompile"));
        Assert.Equal("N'common'", PlanJson.CompiledValue(fresh.Xml()));
        Assert.Contains("PhysicalOp=\"Clustered Index Scan\"", fresh.Xml());
        Assert.DoesNotContain("PhysicalOp=\"Index Seek\"", fresh.Xml());

        // QueryHash is the join key: the cached plan and the fresh compile agree.
        Assert.Equal(cached.GetProperty("queryHash").GetString(), fresh.GetProperty("queryHash").GetString());
    }

    [Fact]
    public async Task Recompile_has_no_cache_row_and_falls_back_to_query_store()
    {
        using var lab = new LabServer();
        Assert.Equal("recompile: 10 rows", await lab.Scenario("recompile"));
        var command = lab.Command(sql => sql.Contains("OPTION (RECOMPILE)"));
        var result = lab.Snapshot(Hash(command));

        Assert.Equal("ok", result.Status());
        Assert.Empty(result.Plans("CachedPlan"));
        var stored = Assert.Single(result.Plans());
        Assert.Equal("QueryStorePlan", stored.GetProperty("label").GetString());
        Assert.Contains("<ShowPlanXML", stored.Xml());
        Assert.Contains(result.Notes(), n => n.Contains("OPTION (RECOMPILE)"));
        Assert.True(stored.GetProperty("queryStore").GetProperty("queryId").GetInt64() > 0);
    }

    [Fact]
    public async Task Every_cache_row_for_a_statement_is_returned()
    {
        using var lab = new LabServer();
        await lab.Scenario("sync-query");
        var command = lab.Command(IsSyncQuery);
        lab.Snapshot(Hash(command));

        // The same text under different SET options gets a cache entry of its own.
        using (var connection = Db.Open())
        {
            using (var set = new SqlCommand("SET ARITHABORT OFF; SET CONCAT_NULL_YIELDS_NULL OFF;", connection))
                set.ExecuteNonQuery();
            using var same = new SqlCommand(command.GetProperty("sql").GetString(), connection);
            foreach (var p in command.GetProperty("parameters").EnumerateArray())
                same.Parameters.Add(p.GetProperty("name").GetString()!, SqlDbType.NVarChar, p.GetProperty("size").GetInt32()).Value = p.GetProperty("value").GetString();
            using var reader = same.ExecuteReader();
            while (reader.Read()) { }
        }

        var refreshed = lab.Request("snapshot", Hash(command));
        var rows = refreshed.Plans("CachedPlan").ToList();
        Assert.True(rows.Count >= 2, $"Expected at least two cache rows, got {rows.Count}");
        Assert.True(rows.Select(r => r.GetProperty("stats").GetProperty("setOptions").GetInt32()).Distinct().Count() >= 2);
    }

    [Fact]
    public async Task Last_actual_plan_appears_when_last_query_plan_stats_is_on()
    {
        Lab.Require();
        Db.Execute("ALTER DATABASE SCOPED CONFIGURATION SET LAST_QUERY_PLAN_STATS = OFF;");
        try
        {
            using var lab = new LabServer();
            Assert.Equal("rows: 37", await lab.Scenario("rows"));
            var command = lab.Command(sql => sql.Contains("SELECT TOP(@"));
            var before = lab.Snapshot(Hash(command));
            Assert.Empty(before.Plans("LastActualPlan"));
            Assert.False(before.GetProperty("permissions").GetProperty("lastQueryPlanStats").GetBoolean());

            // The explicit request the Stats tab button sends.
            var enabled = lab.Request("enablePlanStats", Hash(command));
            Assert.True(enabled.GetProperty("permissions").GetProperty("lastQueryPlanStats").GetBoolean());

            Assert.Equal("rows: 37", await lab.Scenario("rows"));
            var after = lab.Request("snapshot", Hash(command));
            var actual = Assert.Single(after.Plans("LastActualPlan"));
            Assert.Contains("ActualRows=\"37\"", actual.Xml());
            Assert.DoesNotContain("ParameterRuntimeValue", actual.Xml());
        }
        finally
        {
            Db.Execute("ALTER DATABASE SCOPED CONFIGURATION SET LAST_QUERY_PLAN_STATS = OFF;");
        }
    }

    [Fact]
    public async Task Plan_work_on_dml_leaves_row_data_unchanged()
    {
        Lab.Require();
        var touchedBefore = (int)Db.Scalar("SELECT Touched FROM dbo.Items WHERE Id = 42")!;
        var notesBefore = (int)Db.Scalar("SELECT COUNT(*) FROM dbo.Notes")!;
        using var lab = new LabServer();

        Assert.Equal("execute-update: 1 rows", await lab.Scenario("execute-update"));
        Assert.Equal("savechanges-batch: 4 rows", await lab.Scenario("savechanges-batch"));
        var update = lab.Command(sql => sql.StartsWith("UPDATE", StringComparison.Ordinal));
        var insert = lab.Command(sql => sql.Contains("[Notes]"));

        foreach (var command in new[] { update, insert })
        {
            lab.Snapshot(Hash(command));
            var compare = lab.Request("compare", Hash(command));
            Assert.Single(compare.Plans("FreshCompile"));
        }

        Db.ClearPlanCache();
        // No cache row now, so the snapshot goes through the wrapper compile under SHOWPLAN_XML too.
        foreach (var command in new[] { update, insert })
            Assert.NotEmpty(lab.Request("snapshot", Hash(command)).Plans());

        Assert.Equal(touchedBefore + 1, (int)Db.Scalar("SELECT Touched FROM dbo.Items WHERE Id = 42")!);
        Assert.Equal(notesBefore + 4, (int)Db.Scalar("SELECT COUNT(*) FROM dbo.Notes")!);
    }

    private static CapturedCommand TouchUpdate() => new()
    {
        Sql = "UPDATE [Items] SET [Touched] = [Touched] + 1000 WHERE [Id] = @id",
        Parameters = new[] { new CapturedParameter { Name = "@id", DbType = "Int32", ProviderType = "Int", Direction = "Input", Value = 42 } },
    };

    [Fact]
    public void When_showplan_is_not_on_the_exec_never_runs()
    {
        Lab.Require();
        var touchedBefore = (int)Db.Scalar("SELECT Touched FROM dbo.Items WHERE Id = 42")!;
        var command = TouchUpdate();

        // Undo SET SHOWPLAN_XML ON as soon as it runs. Without the confirmation step, the EXEC that follows
        // would run the UPDATE for real.
        PlanSession.AfterShowplanOnForTests = s =>
        {
            using var off = s.Command("SET SHOWPLAN_XML OFF");
            off.ExecuteNonQuery();
        };
        try
        {
            using var template = new SqlConnection(Lab.ConnectionString());
            using var session = PlanSession.Open(template);
            Assert.Throws<ShowplanNotConfirmedException>(() => FreshCompiler.Compile(session, command, command.Parameters));
            Assert.True(session.StateUncertain, "The session must stay marked so its pool is cleared.");
        }
        finally
        {
            PlanSession.AfterShowplanOnForTests = null;
        }

        Assert.Equal(touchedBefore, (int)Db.Scalar("SELECT Touched FROM dbo.Items WHERE Id = 42")!);
        Assert.Equal(0, (int)Db.Scalar("SELECT COUNT(*) FROM tempdb.sys.objects WHERE name LIKE N'#efpi[_]%' AND type = 'P' AND OBJECT_ID(N'tempdb..' + name) IS NOT NULL")!);
    }

    [Fact]
    public void Wrapper_without_showplan_permission_is_refused_and_changes_nothing()
    {
        Lab.Require();
        using var login = new LowPrivilegeLogin();
        var touchedBefore = (int)Db.Scalar("SELECT Touched FROM dbo.Items WHERE Id = 42")!;
        var command = TouchUpdate();

        using var template = new SqlConnection(login.ConnectionString);
        using (var session = PlanSession.Open(template))
        {
            var error = Assert.Throws<SqlException>(() => FreshCompiler.Compile(session, command, command.Parameters));
            Assert.Equal(262, error.Number);
            Assert.False(session.StateUncertain, "Showplan was turned off and the procedure dropped.");
        }

        Assert.Equal(touchedBefore, (int)Db.Scalar("SELECT Touched FROM dbo.Items WHERE Id = 42")!);
    }

    [Fact]
    public async Task After_a_failed_plan_job_the_app_gets_rows_not_plans()
    {
        using var lab = new LabServer();
        Assert.Contains("SqlException 208", await lab.Scenario("failing-command"));
        var failing = lab.Command(sql => sql.Contains("DoesNotExist"));
        var result = lab.Snapshot(Hash(failing));
        Assert.Equal("noPlan", result.Status());
        Assert.Contains(result.Notes(), n => n.Contains("208"));

        for (var i = 0; i < 20; i++)
            Assert.Equal("sync-query: 10 rows, first Item 1", await lab.Scenario("sync-query"));
        Assert.False(lab.HasExited);
    }

    [Fact]
    public void A_session_left_in_showplan_mode_never_returns_to_the_pool()
    {
        Lab.Require();
        var connectionString = Lab.ConnectionString("efpi pool test " + Guid.NewGuid().ToString("N")[..8]);
        using (var app = new SqlConnection(connectionString))
        {
            app.Open();
            using var session = PlanSession.Open(app);
            session.ShowplanOn();
            // Simulates a job that fails before it can turn showplan off: the session is disposed as is.
        }

        for (var i = 0; i < 5; i++)
        {
            using var app = new SqlConnection(connectionString);
            app.Open();
            using var query = new SqlCommand("SELECT COUNT(*) FROM dbo.Items WHERE Category = N'rare'", app);
            using var reader = query.ExecuteReader();
            Assert.Equal("", reader.GetName(0));
            Assert.True(reader.Read());
            Assert.Equal(10, reader.GetInt32(0));
        }
    }

    [Fact]
    public async Task Non_local_host_refuses_plan_work_unless_allowed()
    {
        Lab.Require();
        var address = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
        Assert.NotNull(address);
        var builder = new SqlConnectionStringBuilder(Lab.ConnectionString());
        var port = builder.DataSource.Contains(',') ? builder.DataSource[builder.DataSource.IndexOf(',')..] : "";
        builder.DataSource = address!.ToString() + port;

        using (var refused = new LabServer(connectionString: builder.ConnectionString))
        {
            await refused.Scenario("sync-query");
            var result = refused.Snapshot(Hash(refused.Command(IsSyncQuery)));
            Assert.Equal("notLocal", result.Status());
            Assert.Contains("Allowed hosts", result.GetProperty("message").GetString());
            Assert.Empty(result.Plans());
        }

        using var allowed = new LabServer(new RunOptions { AllowedHosts = address.ToString() }, builder.ConnectionString);
        await allowed.Scenario("sync-query");
        Assert.Equal("ok", allowed.Snapshot(Hash(allowed.Command(IsSyncQuery))).Status());
    }

    [Fact]
    public async Task Low_privilege_login_gets_a_readable_message()
    {
        Lab.Require();
        using var login = new LowPrivilegeLogin();
        using var lab = new LabServer(connectionString: login.ConnectionString);
        Assert.StartsWith("sync-query: 10 rows", await lab.Scenario("sync-query"));
        var result = lab.Snapshot(Hash(lab.Command(IsSyncQuery)));

        Assert.Equal("permission", result.Status());
        Assert.Contains("VIEW SERVER", result.GetProperty("message").GetString());
        Assert.Contains("SHOWPLAN", result.GetProperty("message").GetString());
        var permissions = result.GetProperty("permissions");
        Assert.False(permissions.GetProperty("viewServerState").GetBoolean());
        Assert.False(permissions.GetProperty("showplan").GetBoolean());
    }

    [Fact]
    public void Every_embedded_sql_resource_runs_against_sql_server()
    {
        Lab.Require();
        var names = SqlResources.Names().ToList();
        Assert.Contains("CacheByText", names);
        using var connection = Db.Open();
        try
        {
            foreach (var name in names.OrderBy(n => n, StringComparer.Ordinal))
            {
                if (name is "ShowplanOn" or "StatisticsXmlOn")
                {
                    // Turned on and straight back off, so the rest of the loop runs normally.
                    using (var on = new SqlCommand(SqlResources.Get(name), connection))
                        on.ExecuteNonQuery();
                    using (var probe = new SqlCommand(SqlResources.Get("ShowplanConfirm"), connection))
                    {
                        var plans = Db.Plans(probe);
                        if (name == "ShowplanOn")
                            Assert.Single(plans);
                    }
                    using var off = new SqlCommand(SqlResources.Get(name == "ShowplanOn" ? "ShowplanOff" : "StatisticsXmlOff"), connection);
                    off.ExecuteNonQuery();
                    continue;
                }
                using var command = new SqlCommand(SqlResources.Get(name), connection);
                if (name == "CacheByText")
                    command.Parameters.Add("@text", SqlDbType.NVarChar, -1).Value = "SELECT 1";
                if (name is "CacheByHash" or "QueryStoreByHash")
                    command.Parameters.Add("@hash", SqlDbType.Binary, 8).Value = new byte[8];
                if (name == "QueryStoreHistory")
                    command.Parameters.Add("@hash", SqlDbType.Binary, 8).Value = new byte[8];
                if (name == "TableInfo")
                {
                    command.Parameters.Add("@schema", SqlDbType.NVarChar, 128).Value = "dbo";
                    command.Parameters.Add("@table", SqlDbType.NVarChar, 128).Value = "Items";
                }
                if (name == "PlanStats")
                    command.Parameters.Add("@handle", SqlDbType.VarBinary, 64).Value = new byte[64];
                using var reader = command.ExecuteReader();
                do { while (reader.Read()) { } } while (reader.NextResult());
            }
        }
        finally
        {
            using var off = new SqlCommand("SET SHOWPLAN_XML OFF; SET STATISTICS XML OFF; ALTER DATABASE SCOPED CONFIGURATION SET LAST_QUERY_PLAN_STATS = OFF;", connection);
            off.ExecuteNonQuery();
        }
    }
}
