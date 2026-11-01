using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace QueryLab;

/// <summary>
/// Connection settings and seeding. The database name is always EfInspectorTest, whatever the
/// connection string in EFINSPECTOR_TEST_SQL names, so the lab never touches another database.
/// </summary>
public static class LabDatabase
{
    public const string Variable = "EFINSPECTOR_TEST_SQL";
    public const string DatabaseName = "EfInspectorTest";
    public const int ItemCount = 300_000;
    public const int RareCount = 10;
    private const int SeedVersion = 1;

    public static string? ConnectionString(string? applicationName = null)
    {
        var raw = Environment.GetEnvironmentVariable(Variable);
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var builder = new SqlConnectionStringBuilder(raw) { InitialCatalog = DatabaseName };
        if (applicationName is not null)
            builder.ApplicationName = applicationName;
        return builder.ConnectionString;
    }

    public static string RequireConnectionString(string? applicationName = null) =>
        ConnectionString(applicationName) ?? throw new InvalidOperationException($"Set {Variable} to a SQL Server connection string.");

    public static void Seed(bool force)
    {
        var cs = RequireConnectionString("QueryLab seed");
        using var db = new LabContext(cs, sensitive: false);
        if (!force && IsSeeded(db))
            return;

        db.Database.EnsureDeleted();
        db.Database.EnsureCreated();
        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));
        db.Database.ExecuteSqlRaw($"""
            WITH n AS (
                SELECT TOP ({ItemCount}) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS i
                FROM sys.all_objects a CROSS JOIN sys.all_objects b)
            INSERT INTO dbo.Items (Category, Name, Price, Touched)
            SELECT CASE WHEN i <= {RareCount} THEN N'rare' ELSE N'common' END,
                   CONCAT(N'Item ', i), CAST(i % 1000 AS decimal(10, 2)) + 0.99, 0
            FROM n;
            """);
        db.Database.ExecuteSqlRaw("""
            WITH n AS (SELECT TOP (50) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS i FROM sys.all_objects)
            INSERT INTO dbo.Customers (Name) SELECT CONCAT(N'Customer ', i) FROM n;
            WITH n AS (SELECT TOP (200) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS i FROM sys.all_objects)
            INSERT INTO dbo.Orders (CustomerId, Total) SELECT ((i - 1) % 50) + 1, CAST(i AS decimal(10, 2)) FROM n;
            """);
        db.Database.ExecuteSqlRaw("UPDATE STATISTICS dbo.Items WITH FULLSCAN;");
        db.Database.ExecuteSqlRaw("ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = 170;");
        db.Database.ExecuteSqlRaw("""
            ALTER DATABASE CURRENT SET QUERY_STORE = ON;
            ALTER DATABASE CURRENT SET QUERY_STORE (OPERATION_MODE = READ_WRITE, QUERY_CAPTURE_MODE = ALL);
            """);
        db.Database.ExecuteSqlRaw($"CREATE TABLE dbo.SeedInfo (Version int NOT NULL); INSERT INTO dbo.SeedInfo VALUES ({SeedVersion});");
    }

    private static bool IsSeeded(LabContext db)
    {
        try
        {
            if (!db.Database.CanConnect())
                return false;
            var version = db.Database.SqlQueryRaw<int>("SELECT Version AS Value FROM dbo.SeedInfo").ToList();
            return version.Count == 1 && version[0] == SeedVersion && db.Items.Count() == ItemCount;
        }
        catch (SqlException)
        {
            return false;
        }
    }
}
