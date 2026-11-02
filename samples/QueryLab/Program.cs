#if NET10_0_OR_GREATER
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.Http;
#endif
using Microsoft.EntityFrameworkCore;

namespace QueryLab;

public static class Program
{
    private const string Usage = """
        QueryLab, the EF Plan Inspector sample app.

          QueryLab seed [--force]          create and seed the EfInspectorTest database
          QueryLab run <scenario>... [--sensitive]
          QueryLab serve [--urls <url>] [--sensitive]
          QueryLab bench [count]           time a loop of one simple query
          QueryLab list

        The connection string comes from EFINSPECTOR_TEST_SQL. The database is always EfInspectorTest.
        """;

    public static async Task<int> Main(string[] args)
    {
        var sensitive = args.Contains("--sensitive");
        var rest = args.Where(a => a != "--sensitive").ToArray();
        if (rest.Length == 0)
        {
            Console.WriteLine(Usage);
            return 0;
        }

        if (rest[0] == "list")
        {
            foreach (var name in Scenarios.Names)
                Console.WriteLine(name);
            return 0;
        }

        if (LabDatabase.ConnectionString() is null)
        {
            Console.Error.WriteLine($"Set {LabDatabase.Variable} to a SQL Server connection string.");
            return 3;
        }

        switch (rest[0])
        {
            case "seed":
                LabDatabase.Seed(force: rest.Contains("--force"));
                Console.WriteLine("seeded");
                return 0;
            case "run":
                var scenarios = new Scenarios(sensitive, Console.Out);
                foreach (var name in rest.Skip(1))
                    await scenarios.RunAsync(name);
                return 0;
            case "bench":
                await Bench.RunAsync(rest.Length > 1 ? int.Parse(rest[1]) : 5000, Console.Out);
                return 0;
            case "serve":
#if NET10_0_OR_GREATER
                await Serve(rest, sensitive);
                return 0;
#else
                Console.Error.WriteLine("serve needs the net10.0 build.");
                return 2;
#endif
            default:
                Console.Error.WriteLine(Usage);
                return 2;
        }
    }

#if NET10_0_OR_GREATER
    private static async Task Serve(string[] args, bool sensitive)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        var urlIndex = Array.IndexOf(args, "--urls");
        builder.WebHost.UseUrls(urlIndex >= 0 && urlIndex + 1 < args.Length ? args[urlIndex + 1] : "http://127.0.0.1:0");
        builder.Services.AddScoped(_ => new LabContext(LabDatabase.RequireConnectionString(), sensitive));
        var app = builder.Build();

        app.MapGet("/scenario/{name}", async (string name) =>
        {
            var output = new StringWriter();
            await new Scenarios(sensitive, output).RunAsync(name);
            return output.ToString();
        });

        // Five endpoints with distinct lines, for the concurrency test.
        app.MapGet("/c/a", async (LabContext db) => (await db.Items.TagWith("endpoint a").Where(i => i.Id == 1).ToListAsync()).Count); // @line:endpoint-a
        app.MapGet("/c/b", async (LabContext db) => (await db.Items.TagWith("endpoint b").Where(i => i.Id == 2).ToListAsync()).Count); // @line:endpoint-b
        app.MapGet("/c/c", async (LabContext db) => (await db.Customers.TagWith("endpoint c").Where(c => c.Id == 3).ToListAsync()).Count); // @line:endpoint-c
        app.MapGet("/c/d", async (LabContext db) => (await db.Orders.TagWith("endpoint d").Where(o => o.Id == 4).ToListAsync()).Count); // @line:endpoint-d
        app.MapGet("/c/e", (LabContext db) => db.Items.TagWith("endpoint e").Where(i => i.Id == 5).ToList().Count); // @line:endpoint-e

        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        Console.WriteLine("listening: " + address);
        await app.WaitForShutdownAsync();
    }
#endif
}
