using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace QueryLab;

/// <summary>
/// One method per scenario. Each line that runs a query ends with a "// @line:" marker, which the
/// integration tests use to find the expected call-site line. Keep each query on one line.
/// Output is deterministic so runs with and without the agent can be compared.
/// </summary>
public class Scenarios
{
    public static readonly string[] Names =
    {
        "sync-query", "async-query", "cold-pool-async", "repository", "transaction", "execute-update",
        "savechanges-batch", "inlined-constant", "contains", "split-query", "n-plus-one", "tag-with",
        "tag-with-call-site", "recompile", "failing-command", "sniffing", "rows", "no-parameters", "auto-parameterized",
    };

    private readonly bool _sensitive;
    private readonly TextWriter _out;

    public Scenarios(bool sensitive, TextWriter output)
    {
        _sensitive = sensitive;
        _out = output;
    }

    private LabContext NewContext(string? applicationName = null) =>
        new(LabDatabase.RequireConnectionString(applicationName), _sensitive);

    public Task RunAsync(string name) => name switch
    {
        "sync-query" => Task.Run(SyncQuery),
        "async-query" => AsyncQuery(),
        "cold-pool-async" => ColdPoolAsync(),
        "repository" => RepositoryQuery(),
        "transaction" => Transaction(),
        "execute-update" => Task.Run(ExecuteUpdate),
        "savechanges-batch" => SaveChangesBatch(),
        "inlined-constant" => Task.Run(InlinedConstant),
        "contains" => Task.Run(Contains),
        "split-query" => Task.Run(SplitQuery),
        "n-plus-one" => Task.Run(NPlusOne),
        "tag-with" => Task.Run(TagWith),
        "tag-with-call-site" => Task.Run(TagWithCallSite),
        "recompile" => Task.Run(Recompile),
        "failing-command" => Task.Run(FailingCommand),
        "sniffing" => Task.Run(Sniffing),
        "rows" => Task.Run(Rows),
        "no-parameters" => Task.Run(NoParameters),
        "auto-parameterized" => Task.Run(AutoParameterized),
        _ => throw new ArgumentException($"Unknown scenario '{name}'. Known: {string.Join(", ", Names)}"),
    };

    public void SyncQuery()
    {
        using var db = NewContext();
        var category = "rare";
        var items = db.Items.Where(i => i.Category == category).OrderBy(i => i.Id).ToList(); // @line:sync-query
        _out.WriteLine($"sync-query: {items.Count} rows, first {items[0].Name}");
    }

    public async Task AsyncQuery()
    {
        await using var db = NewContext();
        await Task.Delay(20);
        var minimum = 990m;
        var items = await db.Items.Where(i => i.Category == "rare" && i.Price < minimum).ToListAsync(); // @line:async-query
        _out.WriteLine($"async-query: {items.Count} rows");
    }

    public async Task ColdPoolAsync()
    {
        // A unique application name gets a pool of its own, so the open below is a real async connect.
        var applicationName = "QueryLab cold " + Guid.NewGuid().ToString("N");
        SqlConnection.ClearAllPools();
        await using var db = NewContext(applicationName);
        var id = 3;
        var item = await db.Items.Where(i => i.Id == id).FirstAsync(); // @line:cold-pool-async
        _out.WriteLine($"cold-pool-async: {item.Name}");
    }

    public async Task RepositoryQuery()
    {
        await using var db = NewContext();
        var repository = new Repository<Item>(db);
        var items = await repository.ListAsync(i => i.Category == "rare" && i.Id <= 5); // @line:repository-outer
        _out.WriteLine($"repository: {items.Count} rows");
    }

    public async Task Transaction()
    {
        await using var db = NewContext();
        await using var transaction = await db.Database.BeginTransactionAsync(); // @line:transaction-begin
        var count = await db.Orders.Where(o => o.CustomerId == 7).CountAsync(); // @line:transaction-query
        await transaction.CommitAsync();
        _out.WriteLine($"transaction: {count} orders");
    }

    public void ExecuteUpdate()
    {
        using var db = NewContext();
        var id = 42;
        var affected = db.Items.Where(i => i.Id == id).ExecuteUpdate(s => s.SetProperty(i => i.Touched, i => i.Touched + 1)); // @line:execute-update
        _out.WriteLine($"execute-update: {affected} rows");
    }

    public async Task SaveChangesBatch()
    {
        await using var db = NewContext();
        for (var i = 0; i < 4; i++)
            db.Notes.Add(new Note { Text = "batch note " + i });
        var saved = await db.SaveChangesAsync(); // @line:savechanges-batch
        _out.WriteLine($"savechanges-batch: {saved} rows");
    }

    public void InlinedConstant()
    {
        using var db = NewContext();
        var count = db.Items.Count(i => i.Category == EF.Constant("rare")); // @line:inlined-constant
        _out.WriteLine($"inlined-constant: {count}");
    }

    public void Contains()
    {
        using var db = NewContext();
        var ids = new[] { 2, 4, 8 };
        var items = db.Items.Where(i => ids.Contains(i.Id)).OrderBy(i => i.Id).ToList(); // @line:contains
        _out.WriteLine($"contains: {items.Count} rows");
    }

    public void SplitQuery()
    {
        using var db = NewContext();
        var customers = db.Customers.Include(c => c.Orders).Where(c => c.Id <= 3).OrderBy(c => c.Id).AsSplitQuery().ToList(); // @line:split-query
        _out.WriteLine($"split-query: {customers.Count} customers, {customers.Sum(c => c.Orders.Count)} orders");
    }

    public void NPlusOne()
    {
        using var db = NewContext();
        var customers = db.Customers.OrderBy(c => c.Id).Take(20).ToList(); // @line:n-plus-one-customers
        var total = 0;
        foreach (var customer in customers)
        {
            total += db.Orders.Where(o => o.CustomerId == customer.Id).ToList().Count; // @line:n-plus-one
        }
        _out.WriteLine($"n-plus-one: {customers.Count} customers, {total} orders");
    }

    public void TagWith()
    {
        using var db = NewContext();
        var count = db.Customers.TagWith("QueryLab tagged query").Count(c => c.Id > 10); // @line:tag-with
        _out.WriteLine($"tag-with: {count}");
    }

    public void TagWithCallSite()
    {
        using var db = NewContext();
        var count = db.Customers.TagWithCallSite().Count(c => c.Id > 20); // @line:tag-with-call-site
        _out.WriteLine($"tag-with-call-site: {count}");
    }

    public void Recompile()
    {
        using var db = NewContext();
        var category = "rare";
        var items = db.Items.TagWith(RecompileInterceptor.RecompileTag).Where(i => i.Category == category).ToList(); // @line:recompile
        _out.WriteLine($"recompile: {items.Count} rows");
    }

    public void FailingCommand()
    {
        using var db = NewContext();
        try
        {
            db.Database.ExecuteSqlRaw("SELECT Missing FROM dbo.DoesNotExist"); // @line:failing-command
            _out.WriteLine("failing-command: no error");
        }
        catch (SqlException ex)
        {
            _out.WriteLine($"failing-command: {ex.GetType().FullName} {ex.Number}: {ex.Message}");
        }
    }

    public void Sniffing()
    {
        using var db = NewContext();
        foreach (var category in new[] { "rare", "common" })
        {
            var total = SumForCategory(db, category);
            _out.WriteLine($"sniffing {category}: {total}");
        }
    }

    private static decimal SumForCategory(LabContext db, string category)
    {
        return db.Items.Where(i => i.Category == category).Sum(i => i.Price); // @line:sniffing
    }

    public void Rows()
    {
        using var db = NewContext();
        var limit = 37;
        var names = db.Items.OrderBy(i => i.Id).Take(limit).Select(i => i.Name).ToList(); // @line:rows
        _out.WriteLine($"rows: {names.Count}");
    }

    public void NoParameters()
    {
        using var db = NewContext();
        var cheap = db.Items.Where(i => i.Price < 5m && i.Category == "rare").Select(i => i.Id).ToList(); // @line:no-parameters
        _out.WriteLine($"no-parameters: {cheap.Count}");
    }

    public void AutoParameterized()
    {
        using var db = NewContext();
        // No TOP, one table, equality on the key: a statement SQL Server parameterizes by itself.
        var names = db.Items.Where(i => i.Id == 5).Select(i => i.Name).ToList(); // @line:auto-parameterized
        _out.WriteLine($"auto-parameterized: {names[0]}");
    }
}
