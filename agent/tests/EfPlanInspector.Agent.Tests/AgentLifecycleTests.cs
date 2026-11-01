using EfPlanInspector.Agent;
using EfPlanInspector.Testing;

namespace EfPlanInspector.Agent.Tests;

[CollectionDefinition("Console", DisableParallelization = true)]
public class ConsoleCollection;

[Collection("Console")]
public class AgentLifecycleTests
{
    private static AgentConfig Config(string socket, string token) => new()
    {
        SocketPath = socket,
        Token = token,
        HandshakeTimeout = TimeSpan.FromSeconds(2),
    };

    private static (InspectorAgent Agent, string Output) StartQuietly(AgentConfig config)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var captured = new StringWriter();
        Console.SetOut(captured);
        Console.SetError(captured);
        try
        {
            var agent = InspectorAgent.Start(config);
            agent.WaitUntilSettled(TimeSpan.FromSeconds(5));
            return (agent, captured.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    [Fact]
    public void Stays_quiet_when_the_socket_does_not_exist()
    {
        var (agent, output) = StartQuietly(Config("/tmp/efpi-missing-" + Guid.NewGuid().ToString("N")[..8] + ".sock", "t"));
        using (agent)
        {
            Assert.Equal(AgentState.Disabled, agent.State);
            Assert.Equal("", output);
        }
    }

    [Fact]
    public void Stays_quiet_when_the_socket_path_is_not_a_socket()
    {
        var file = Path.GetTempFileName();
        try
        {
            var (agent, output) = StartQuietly(Config(file, "t"));
            using (agent)
            {
                Assert.Equal(AgentState.Disabled, agent.State);
                Assert.Equal("", output);
            }
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Stays_quiet_and_sends_nothing_after_a_bad_token()
    {
        using var server = new TestSocketServer("right-token");
        var (agent, output) = StartQuietly(Config(server.SocketPath, "wrong-token"));
        using (agent)
        {
            Assert.Equal(AgentState.Disabled, agent.State);
            Assert.Equal("", output);
            Assert.Equal(1, server.Rejected);
            Assert.Empty(server.Messages);
        }
    }

    [Fact]
    public void Connects_with_the_right_token()
    {
        using var server = new TestSocketServer("right-token");
        var (agent, output) = StartQuietly(Config(server.SocketPath, "right-token"));
        using (agent)
        {
            Assert.Equal(AgentState.Running, agent.State);
            Assert.Equal("", output);
            var hello = Assert.Single(server.Hellos);
            Assert.Equal(Environment.ProcessId, hello.GetProperty("pid").GetInt32());
            Assert.Equal(Protocol.Version, hello.GetProperty("protocol").GetInt32());
        }
    }

    [Fact]
    public void Disables_itself_when_the_plugin_goes_away()
    {
        using var server = new TestSocketServer("token");
        var (agent, _) = StartQuietly(Config(server.SocketPath, "token"));
        using (agent)
        {
            Assert.Equal(AgentState.Running, agent.State);
            server.DropClients();
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (agent.State != AgentState.Disabled && DateTime.UtcNow < deadline)
                Thread.Sleep(20);
            Assert.Equal(AgentState.Disabled, agent.State);
            agent.Send(Protocol.Dropped(1));
        }
    }

    [Fact]
    public void Ignores_old_ef_versions()
    {
        Assert.False(EfCapture.IsSupportedVersion(new Version(7, 0, 0, 0)));
        Assert.True(EfCapture.IsSupportedVersion(new Version(8, 0, 0, 0)));
        Assert.True(EfCapture.IsSupportedVersion(new Version(10, 0, 0, 0)));
        Assert.False(EfCapture.IsSupportedVersion(null));
    }
}
