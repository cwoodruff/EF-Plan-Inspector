using Microsoft.EntityFrameworkCore;

namespace QueryLab;

public class Item
{
    public int Id { get; set; }
    public string Category { get; set; } = "";
    public string Name { get; set; } = "";
    public decimal Price { get; set; }
    public int Touched { get; set; }
}

public class Customer
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public List<Order> Orders { get; set; } = new();
}

public class Order
{
    public int Id { get; set; }
    public int CustomerId { get; set; }
    public decimal Total { get; set; }
}

public class Note
{
    public int Id { get; set; }
    public string Text { get; set; } = "";
}

public class LabContext : DbContext
{
    private readonly string _connectionString;
    private readonly bool _sensitive;

    public LabContext(string connectionString, bool sensitive)
    {
        _connectionString = connectionString;
        _sensitive = sensitive;
    }

    public DbSet<Item> Items => Set<Item>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<Note> Notes => Set<Note>();

    protected override void OnConfiguring(DbContextOptionsBuilder options)
    {
        options.UseSqlServer(_connectionString);
        options.AddInterceptors(new RecompileInterceptor());
        if (EchoInterceptor.Enabled)
            options.AddInterceptors(new EchoInterceptor());
        if (_sensitive)
            options.EnableSensitiveDataLogging();
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Item>(e =>
        {
            e.Property(i => i.Category).HasMaxLength(20);
            e.Property(i => i.Name).HasMaxLength(100);
            e.Property(i => i.Price).HasPrecision(10, 2);
            // Deliberately not covering: a seek on Category needs key lookups for the other columns.
            e.HasIndex(i => i.Category).HasDatabaseName("IX_Items_Category");
        });
        model.Entity<Customer>(e => e.Property(c => c.Name).HasMaxLength(100));
        model.Entity<Order>(e => e.Property(o => o.Total).HasPrecision(10, 2));
        model.Entity<Note>(e => e.Property(n => n.Text).HasMaxLength(200));
    }
}
