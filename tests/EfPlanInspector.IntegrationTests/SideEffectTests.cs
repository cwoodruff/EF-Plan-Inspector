using Microsoft.Data.SqlClient;

namespace EfPlanInspector.IntegrationTests;

[CollectionDefinition("Database state", DisableParallelization = true)]
public class DatabaseStateCollection;

[Collection("Database state")]
public class SideEffectTests
{
    private static readonly string[] AllScenarios = ScenarioLines.Expected.Keys.ToArray();

    private sealed record Snapshot(long ItemsChecksum, int Touched42, int Notes, long CustomersChecksum, long OrdersChecksum);

    private static Snapshot Take()
    {
        using var connection = new SqlConnection(Lab.ConnectionString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
              (SELECT CHECKSUM_AGG(CHECKSUM(Id, Category, Name, Price)) FROM dbo.Items),
              (SELECT Touched FROM dbo.Items WHERE Id = 42),
              (SELECT COUNT(*) FROM dbo.Notes),
              (SELECT CHECKSUM_AGG(CHECKSUM(*)) FROM dbo.Customers),
              (SELECT CHECKSUM_AGG(CHECKSUM(*)) FROM dbo.Orders);
            """;
        using var reader = command.ExecuteReader();
        reader.Read();
        return new Snapshot(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3), reader.GetInt32(4));
    }

    [Theory]
    [InlineData("net8.0")]
    [InlineData("net10.0")]
    public void App_output_and_row_data_match_with_and_without_the_agent(string framework)
    {
        var setup = Lab.Require();
        var args = new[] { "run" }.Concat(AllScenarios).ToArray();

        var before = Take();
        var without = LabRun.Start(setup, args, new RunOptions { Framework = framework, WithAgent = false, Echo = false });
        var middle = Take();
        var with = LabRun.Start(setup, args, new RunOptions { Framework = framework, Echo = false });
        var after = Take();

        Assert.Equal(0, without.ExitCode);
        Assert.Equal(0, with.ExitCode);
        Assert.Equal(without.Output, with.Output);
        Assert.Equal(without.Error, with.Error);
        Assert.NotEmpty(with.Commands);

        // Each run changes exactly what its scenarios change: one ExecuteUpdate and four inserted notes.
        Assert.Equal(middle.Touched42 - before.Touched42, after.Touched42 - middle.Touched42);
        Assert.Equal(1, after.Touched42 - middle.Touched42);
        Assert.Equal(middle.Notes - before.Notes, after.Notes - middle.Notes);
        Assert.Equal(before.ItemsChecksum, after.ItemsChecksum);
        Assert.Equal(before.CustomersChecksum, after.CustomersChecksum);
        Assert.Equal(before.OrdersChecksum, after.OrdersChecksum);
    }
}

public class CredentialTests
{
    [Fact]
    public void Clone_opens_after_the_password_is_stripped_on_sql_auth()
    {
        Lab.Require();
        var builder = new SqlConnectionStringBuilder(Lab.ConnectionString());
        if (builder.IntegratedSecurity)
            Assert.Skip("The test connection string uses integrated security; this fact is about SQL authentication.");

        using var connection = new SqlConnection(builder.ConnectionString);
        connection.Open();
        Assert.False(new SqlConnectionStringBuilder(connection.ConnectionString).ContainsKey("Password")
                     && new SqlConnectionStringBuilder(connection.ConnectionString).Password.Length > 0);

        using var clone = (SqlConnection)((ICloneable)connection).Clone();
        clone.Open();
        using var command = clone.CreateCommand();
        command.CommandText = "SELECT DB_NAME()";
        Assert.Equal(Lab.Database, command.ExecuteScalar());
    }
}
