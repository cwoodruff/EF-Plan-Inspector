using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using EfPlanInspector.Testing;
using Microsoft.Data.SqlClient;

namespace EfPlanInspector.IntegrationTests;

/// <summary>
/// Shared setup: checks the connection string, builds and seeds QueryLab, and copies the agent to a folder
/// whose path contains a space. Built once per test run.
/// </summary>
public static class Lab
{
    public const string Variable = "EFINSPECTOR_TEST_SQL";
    public const string Database = "EfInspectorTest";
    public static readonly string[] Frameworks = { "net8.0", "net10.0" };

    private static readonly Lazy<Setup> Shared = new(CreateSetup, LazyThreadSafetyMode.ExecutionAndPublication);

    public static string RepoRoot { get; } = FindRepoRoot();

    public static string QueryLabDir => Path.Combine(RepoRoot, "samples", "QueryLab");

    /// <summary>Skips the calling test with a clear message when no SQL Server is configured.</summary>
    public static Setup Require()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
            Assert.Skip($"{Variable} is not set. Integration tests need a SQL Server connection string; they use only the {Database} database.");
        return Shared.Value;
    }

    /// <summary>A connection string to EfInspectorTest, whatever database the variable names.</summary>
    public static string ConnectionString(string? applicationName = null)
    {
        var builder = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(Variable)) { InitialCatalog = Database };
        if (applicationName is not null)
            builder.ApplicationName = applicationName;
        return builder.ConnectionString;
    }

    public sealed record Setup(string AgentPath, IReadOnlyDictionary<string, (string File, int Line)> Markers);

    private static Setup CreateSetup()
    {
        RunTool("dotnet", $"build \"{QueryLabDir}\" -c Debug -nologo -v q", TimeSpan.FromMinutes(5));
        RunTool("dotnet", $"\"{QueryLabDll("net10.0")}\" seed", TimeSpan.FromMinutes(5));

        var agentSource = typeof(EfPlanInspector.Agent.SqlHash).Assembly.Location;
        var agentDir = Path.Combine(Path.GetTempPath(), "efpi agent " + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(agentDir);
        var agentPath = Path.Combine(agentDir, "EfPlanInspector.Agent.dll");
        File.Copy(agentSource, agentPath);
        var pdb = Path.ChangeExtension(agentSource, ".pdb");
        if (File.Exists(pdb))
            File.Copy(pdb, Path.ChangeExtension(agentPath, ".pdb"));

        return new Setup(agentPath, ReadMarkers());
    }

    public static string QueryLabDll(string framework) =>
        Path.Combine(QueryLabDir, "bin", "Debug", framework, "QueryLab.dll");

    /// <summary>Finds every "// @line:name" marker in QueryLab's sources.</summary>
    private static IReadOnlyDictionary<string, (string File, int Line)> ReadMarkers()
    {
        var markers = new Dictionary<string, (string, int)>();
        foreach (var file in Directory.GetFiles(QueryLabDir, "*.cs"))
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var match = Regex.Match(lines[i], @"// @line:(?<name>[\w-]+)\s*$");
                if (match.Success)
                    markers.Add(match.Groups["name"].Value, (Path.GetFullPath(file), i + 1));
            }
        }
        return markers;
    }

    private static void RunTool(string exe, string args, TimeSpan timeout)
    {
        var start = new ProcessStartInfo(exe, args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = RepoRoot,
        };
        start.Environment.Remove("DOTNET_STARTUP_HOOKS");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(timeout))
        {
            process.Kill(true);
            throw new TimeoutException($"{exe} {args} timed out");
        }
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"{exe} {args} failed ({process.ExitCode}):\n{output.Result}\n{error.Result}");
    }

    private static string FindRepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "EfPlanInspector.slnx")))
            dir = Path.GetDirectoryName(dir);
        return dir ?? throw new DirectoryNotFoundException("Repository root not found.");
    }
}

/// <summary>Options for one QueryLab process.</summary>
public sealed record RunOptions
{
    public string Framework { get; init; } = "net10.0";
    public bool WithAgent { get; init; } = true;
    public bool Reveal { get; init; }
    public bool Sensitive { get; init; }
    public bool Echo { get; init; } = true;
    public string? AllowedHosts { get; init; }
}

/// <summary>Result of one QueryLab process run with a test socket server standing in for the plugin.</summary>
public sealed class LabRun
{
    public int ExitCode { get; init; }
    public string Output { get; init; } = "";
    public string Error { get; init; } = "";
    public IReadOnlyList<JsonElement> Messages { get; init; } = Array.Empty<JsonElement>();
    public IReadOnlyList<JsonElement> Hellos { get; init; } = Array.Empty<JsonElement>();
    public IReadOnlyList<Echoed> Echoes { get; init; } = Array.Empty<Echoed>();

    public IEnumerable<JsonElement> Commands => Messages.Where(m => m.GetProperty("type").GetString() == "command");

    public IEnumerable<JsonElement> Rows => Messages.Where(m => m.GetProperty("type").GetString() == "rows");

    public sealed record Echoed(string Sql, IReadOnlyList<(string Name, string? Value)> Parameters);

    public static LabRun Start(Lab.Setup setup, string[] args, RunOptions options, TimeSpan? timeout = null)
    {
        using var server = new TestSocketServer(Guid.NewGuid().ToString("N"));
        var start = Prepare(setup, args, options, server);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(timeout ?? TimeSpan.FromMinutes(2)))
        {
            process.Kill(true);
            throw new TimeoutException("QueryLab " + string.Join(' ', args) + " timed out");
        }
        process.WaitForExit();
        if (options.WithAgent)
            server.WaitFor(s => s.Closed >= s.Hellos.Count && s.Hellos.Count > 0, TimeSpan.FromSeconds(10));
        return Collect(process.ExitCode, output.Result, error.Result, server);
    }

    internal static ProcessStartInfo Prepare(Lab.Setup setup, string[] args, RunOptions options, TestSocketServer server)
    {
        var all = new List<string> { Lab.QueryLabDll(options.Framework) };
        all.AddRange(args);
        if (options.Sensitive)
            all.Add("--sensitive");
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Lab.QueryLabDir,
        };
        foreach (var a in all)
            start.ArgumentList.Add(a);
        start.Environment.Remove("DOTNET_STARTUP_HOOKS");
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("EFINSPECTOR_", StringComparison.Ordinal) && k != Lab.Variable).ToList())
            start.Environment.Remove(key);
        if (options.Echo)
            start.Environment["QUERYLAB_ECHO_SQL"] = "1";
        if (options.WithAgent)
        {
            start.Environment["DOTNET_STARTUP_HOOKS"] = setup.AgentPath;
            start.Environment["EFINSPECTOR_SOCKET"] = server.SocketPath;
            start.Environment["EFINSPECTOR_TOKEN"] = server.Token;
            start.Environment["EFINSPECTOR_PROJECT_ROOT"] = Lab.QueryLabDir;
            start.Environment["EFINSPECTOR_REVEAL_PARAMS"] = options.Reveal ? "1" : "0";
            if (options.AllowedHosts is not null)
                start.Environment["EFINSPECTOR_ALLOWED_HOSTS"] = options.AllowedHosts;
        }
        return start;
    }

    internal static LabRun Collect(int exitCode, string output, string error, TestSocketServer server)
    {
        var echoes = new List<Echoed>();
        var otherErrors = new StringBuilder();
        foreach (var line in error.Split('\n'))
        {
            if (line.StartsWith("querylab-echo ", StringComparison.Ordinal))
            {
                using var doc = JsonDocument.Parse(line["querylab-echo ".Length..]);
                var root = doc.RootElement;
                echoes.Add(new Echoed(
                    root.GetProperty("sql").GetString()!,
                    root.GetProperty("parameters").EnumerateArray()
                        .Select(p => (p.GetProperty("name").GetString()!, p.GetProperty("value").GetString()))
                        .ToList()));
            }
            else if (line.Trim().Length > 0)
            {
                otherErrors.AppendLine(line);
            }
        }
        return new LabRun
        {
            ExitCode = exitCode,
            Output = output,
            Error = otherErrors.ToString(),
            Messages = server.Messages.ToList(),
            Hellos = server.Hellos.ToList(),
            Echoes = echoes,
        };
    }
}
