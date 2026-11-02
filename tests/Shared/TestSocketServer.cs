using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace EfPlanInspector.Testing;

/// <summary>Stands in for the plugin: accepts agents on a Unix socket, checks the token and records messages.</summary>
public sealed class TestSocketServer : IDisposable
{
    private readonly Socket _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Socket> _clients = new();
    private readonly List<NetworkStream> _streams = new();

    public TestSocketServer(string token, bool acceptToken = true)
    {
        Token = token;
        AcceptToken = acceptToken;
        SocketPath = Path.Combine("/tmp", "efpi-t" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".sock");
        _listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        _listener.Bind(new UnixDomainSocketEndPoint(SocketPath));
        _listener.Listen(16);
        _ = Task.Run(AcceptLoop);
    }

    public string SocketPath { get; }
    public string Token { get; }
    public bool AcceptToken { get; set; }
    public ConcurrentQueue<JsonElement> Messages { get; } = new();
    public ConcurrentQueue<JsonElement> Hellos { get; } = new();
    public int Rejected;
    public int Accepted;
    public int Closed;

    /// <summary>Lines the server sends to every agent after the welcome.</summary>
    public Func<JsonElement, string?>? OnMessage { get; set; }

    public IEnumerable<JsonElement> OfType(string type) =>
        Messages.Where(m => m.GetProperty("type").GetString() == type);

    public bool WaitFor(Func<TestSocketServer, bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition(this))
                return true;
            Thread.Sleep(20);
        }
        return condition(this);
    }

    /// <summary>Sends one line to every connected agent.</summary>
    public void Send(string line)
    {
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        lock (_streams)
        {
            foreach (var stream in _streams)
                stream.Write(bytes, 0, bytes.Length);
        }
    }

    /// <summary>Closes every agent connection, as if the IDE went away mid-run.</summary>
    public void DropClients()
    {
        lock (_clients)
        {
            foreach (var c in _clients)
            {
                try { c.Shutdown(SocketShutdown.Both); } catch { }
                c.Dispose();
            }
            _clients.Clear();
        }
    }

    private async Task AcceptLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await _listener.AcceptAsync(_stop.Token);
            }
            catch
            {
                return;
            }
            lock (_clients)
                _clients.Add(client);
            _ = Task.Run(() => Serve(client));
        }
    }

    private async Task Serve(Socket client)
    {
        try
        {
            await using var stream = new NetworkStream(client, ownsSocket: false);
            using var reader = new StreamReader(stream, new UTF8Encoding(false));
            var helloLine = await reader.ReadLineAsync();
            if (helloLine is null)
                return;
            var hello = JsonDocument.Parse(helloLine).RootElement.Clone();
            Hellos.Enqueue(hello);
            if (!AcceptToken || hello.GetProperty("token").GetString() != Token)
            {
                Interlocked.Increment(ref Rejected);
                client.Dispose();
                return;
            }
            var welcome = Encoding.UTF8.GetBytes("{\"type\":\"welcome\",\"protocol\":1}\n");
            await stream.WriteAsync(welcome);
            Interlocked.Increment(ref Accepted);
            lock (_streams)
                _streams.Add(stream);
            string? line;
            while ((line = await reader.ReadLineAsync()) is not null)
            {
                var message = JsonDocument.Parse(line).RootElement.Clone();
                Messages.Enqueue(message);
                var reply = OnMessage?.Invoke(message);
                if (reply is not null)
                    await stream.WriteAsync(Encoding.UTF8.GetBytes(reply + "\n"));
            }
        }
        catch
        {
            // Connection dropped.
        }
        finally
        {
            Interlocked.Increment(ref Closed);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        DropClients();
        _listener.Dispose();
        try { File.Delete(SocketPath); } catch { }
    }
}
