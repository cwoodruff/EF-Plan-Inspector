using EfPlanInspector.Agent;

namespace EfPlanInspector.Agent.Tests;

public class HookListTests
{
    private const string Own = "/Applications/Rider Plugins/ef-plan-inspector/agent/EfPlanInspector.Agent.dll";

    [Fact]
    public void Removes_only_our_entry()
    {
        var result = HookList.RemoveOwnEntry("/tools/watch/Hook.dll:" + Own, Own, ':');
        Assert.Equal("/tools/watch/Hook.dll", result);
    }

    [Fact]
    public void Keeps_order_of_other_hooks()
    {
        var result = HookList.RemoveOwnEntry("/a/One.dll:" + Own + ":/b/Two.dll", Own, ':');
        Assert.Equal("/a/One.dll:/b/Two.dll", result);
    }

    [Fact]
    public void Returns_null_when_only_our_entry_was_there()
    {
        Assert.Null(HookList.RemoveOwnEntry(Own, Own, ':'));
    }

    [Fact]
    public void Removes_our_entry_by_file_name_from_another_folder()
    {
        var result = HookList.RemoveOwnEntry("/old copy/EfPlanInspector.Agent.dll;C:\\w\\Hook.dll", Own, ';');
        Assert.Equal("C:\\w\\Hook.dll", result);
    }

    [Fact]
    public void Removes_our_entry_given_as_assembly_name()
    {
        Assert.Equal("Other.Hook", HookList.RemoveOwnEntry("EfPlanInspector.Agent:Other.Hook", Own, ':'));
    }

    [Fact]
    public void Leaves_a_list_without_our_entry_unchanged()
    {
        Assert.Equal("/a/One.dll:/b/Two.dll", HookList.RemoveOwnEntry("/a/One.dll:/b/Two.dll", Own, ':'));
    }

    [Fact]
    public void Drops_empty_entries()
    {
        Assert.Equal("/a/One.dll", HookList.RemoveOwnEntry(":/a/One.dll::" + Own, Own, ':'));
    }
}

public class ConfigTests
{
    [Fact]
    public void Missing_socket_or_token_disables_the_agent()
    {
        Assert.Null(AgentConfig.FromValues(_ => null));
        Assert.Null(AgentConfig.FromValues(n => n == AgentConfig.SocketVariable ? "/tmp/x.sock" : null));
        Assert.Null(AgentConfig.FromValues(n => n == AgentConfig.TokenVariable ? "abc" : null));
    }

    [Fact]
    public void Reads_every_variable()
    {
        var values = new Dictionary<string, string>
        {
            [AgentConfig.SocketVariable] = "/tmp/efpi-1.sock",
            [AgentConfig.TokenVariable] = "secret",
            [AgentConfig.ProjectRootVariable] = "/work/app",
            [AgentConfig.RevealParamsVariable] = "1",
            [AgentConfig.AllowedHostsVariable] = "db1, db2.local ;db3",
        };
        var config = AgentConfig.FromValues(n => values.GetValueOrDefault(n))!;
        Assert.Equal("/tmp/efpi-1.sock", config.SocketPath);
        Assert.Equal("secret", config.Token);
        Assert.Equal("/work/app", config.ProjectRoot);
        Assert.True(config.RevealParameters);
        Assert.Equal(new[] { "db1", "db2.local", "db3" }, config.AllowedHosts);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("0", false)]
    [InlineData("1", true)]
    [InlineData("true", true)]
    public void Reveal_is_off_unless_set(string? value, bool expected)
    {
        var config = AgentConfig.FromValues(n => n switch
        {
            AgentConfig.SocketVariable => "/tmp/s",
            AgentConfig.TokenVariable => "t",
            AgentConfig.RevealParamsVariable => value,
            _ => null,
        })!;
        Assert.Equal(expected, config.RevealParameters);
    }

    [Theory]
    [InlineData("JetBrains.Debugger.Worker", "JetBrains.Debugger.Worker", true)]
    [InlineData(null, "JetBrains.Debugger.Worker64c", true)]
    [InlineData("QueryLab", "dotnet", false)]
    [InlineData("QueryLab", "QueryLab", false)]
    public void Rider_debugger_worker_is_left_alone(string? entry, string process, bool expected)
    {
        Assert.Equal(expected, ProcessFilter.IsToolingProcess(entry, process));
    }
}

public class QueueTests
{
    [Fact]
    public void Drops_oldest_and_counts_when_full()
    {
        var queue = new EventQueue<int>(3);
        for (var i = 1; i <= 5; i++)
            queue.Enqueue(i);

        Assert.Equal(2, queue.Dropped);
        var left = new List<int>();
        while (queue.Reader.TryRead(out var item))
            left.Add(item);
        Assert.Equal(new[] { 3, 4, 5 }, left);
    }

    [Fact]
    public void Nothing_is_dropped_below_capacity()
    {
        var queue = new EventQueue<int>(10);
        for (var i = 0; i < 10; i++)
            queue.Enqueue(i);
        Assert.Equal(0, queue.Dropped);
    }

    [Fact]
    public void Enqueue_never_blocks_when_nobody_reads()
    {
        var queue = new EventQueue<int>(100);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 100_000; i++)
            queue.Enqueue(i);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
        Assert.Equal(100_000 - 100, queue.Dropped);
    }
}
