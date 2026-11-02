using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace EfPlanInspector.Agent;

internal enum AgentState
{
    Starting,
    Running,
    Disabled,
}

/// <summary>
/// Owns the connection to the plugin. Capture starts at once and queues events; the sender starts only after
/// the plugin accepts the token. Any failure disables the agent and leaves the app running.
/// </summary>
internal sealed class InspectorAgent : IDisposable
{
    private static readonly TimeSpan ExitFlushTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan PlanFlushTimeout = TimeSpan.FromSeconds(2);

    private readonly AgentConfig _config;
    private readonly EventQueue<object> _queue;
    private readonly EfCapture _capture;
    private readonly Plans.PlanService _plans;
    private readonly ManualResetEventSlim _senderDone = new(false);
    private readonly object _writeGate = new();
    private Socket? _socket;
    private NetworkStream? _stream;
    private Stream? _input;
    private volatile AgentState _state = AgentState.Starting;
    private long _droppedSent;

    public static InspectorAgent? Current { get; private set; }

    private InspectorAgent(AgentConfig config)
    {
        _config = config;
        _queue = new EventQueue<object>(config.QueueCapacity);
        _capture = new EfCapture(new CallSiteResolver(config.ProjectRoot), Enqueue, Fail);
        _plans = new Plans.PlanService(config, Send);
        _capture.CommandCompleted += _plans.OnCommand;
    }

    public AgentState State => _state;

    public string? DisabledReason { get; private set; }

    public EfCapture Capture => _capture;

    public AgentConfig Config => _config;

    public static InspectorAgent Start(AgentConfig config)
    {
        var agent = new InspectorAgent(config);
        Current = agent;
        agent.Begin();
        return agent;
    }

    private void Begin()
    {
        try
        {
            _capture.Start();
            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
            var thread = new Thread(Run) { IsBackground = true, Name = "EF Plan Inspector sender" };
            thread.Start();
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    /// <summary>Blocks until the handshake finishes or fails. For tests and short-lived processes.</summary>
    public bool WaitUntilSettled(TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        while (_state == AgentState.Starting && watch.Elapsed < timeout)
            Thread.Sleep(10);
        return _state != AgentState.Starting;
    }

    private void Run()
    {
        try
        {
            Connect();
            if (!Handshake())
                return;
            _state = AgentState.Running;
            var reader = new Thread(ReceiveLoop) { IsBackground = true, Name = "EF Plan Inspector receiver" };
            reader.Start();
            SendLoop();
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
        finally
        {
            _senderDone.Set();
        }
    }

    private void Connect()
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            socket.Connect(new UnixDomainSocketEndPoint(_config.SocketPath));
        }
        catch
        {
            socket.Dispose();
            throw;
        }
        _socket = socket;
        _stream = new NetworkStream(socket, ownsSocket: true);
        _input = new BufferedStream(_stream, 64 * 1024);
    }

    private bool Handshake()
    {
        var process = Process.GetCurrentProcess();
        Write(Protocol.Hello(
            _config.Token,
            process.Id,
            process.ProcessName,
            RuntimeInformation.FrameworkDescription,
            DateTimeOffset.UtcNow));

        _socket!.ReceiveTimeout = (int)_config.HandshakeTimeout.TotalMilliseconds;
        var line = LineReader.ReadLine(_input!);
        _socket.ReceiveTimeout = 0;
        if (line is null || ReadType(line) != "welcome")
        {
            Fail(null, "The plugin did not accept the connection.");
            return false;
        }
        return true;
    }

    private void SendLoop()
    {
        var reader = _queue.Reader;
        while (reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
        {
            while (reader.TryRead(out var item))
            {
                if (_state == AgentState.Disabled)
                    return;
                var bytes = Serialize(item);
                if (bytes is not null)
                    Write(bytes);
            }
            var dropped = _queue.Dropped;
            if (dropped != _droppedSent)
            {
                _droppedSent = dropped;
                Write(Protocol.Dropped(dropped));
            }
        }
    }

    private byte[]? Serialize(object item) => item switch
    {
        CapturedCommand command => Protocol.Command(command, command.LogParameterValues || _config.RevealParameters),
        RowsMessage rows => Protocol.Rows(rows.CommandId, rows.ReadCount),
        byte[] raw => raw,
        _ => null,
    };

    private void ReceiveLoop()
    {
        try
        {
            while (_state == AgentState.Running)
            {
                var line = LineReader.ReadLine(_input!);
                if (line is null)
                {
                    Fail(null, "The plugin closed the connection.");
                    return;
                }
                HandleRequest(line);
            }
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    private void HandleRequest(byte[] line)
    {
        using var doc = JsonDocument.Parse(line);
        if (doc.RootElement.TryGetProperty("type", out var type) && type.GetString() == "request")
            _plans.Handle(doc.RootElement.Clone());
    }

    /// <summary>Sends a pre-built message from any thread.</summary>
    public void Send(byte[] message) => Enqueue(message);

    private void Enqueue(object item)
    {
        if (_state != AgentState.Disabled)
            _queue.Enqueue(item);
    }

    private void Write(byte[] bytes)
    {
        lock (_writeGate)
            _stream!.Write(bytes, 0, bytes.Length);
    }

    private static string? ReadType(byte[] line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            return doc.RootElement.TryGetProperty("type", out var type) ? type.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void OnProcessExit(object? sender, EventArgs e)
    {
        try
        {
            // Test runs and console apps exit quickly; give queued events a moment to reach the plugin.
            if (_state == AgentState.Disabled)
                return;
            // Snapshots for statements the app just ran are worth a short wait.
            _plans.WaitIdle(PlanFlushTimeout);
            _queue.Complete();
            _senderDone.Wait(ExitFlushTimeout);
        }
        catch
        {
            // Never delay or break shutdown.
        }
    }

    private void Fail(Exception? ex) => Fail(ex, Describe(ex));

    private void Fail(Exception? ex, string reason)
    {
        if (_state == AgentState.Disabled)
            return;
        var wasRunning = _state == AgentState.Running;
        _state = AgentState.Disabled;
        DisabledReason = reason;
        try
        {
            // An internal failure is worth telling the plugin about; a broken connection has no one to tell.
            if (wasRunning && ex is not null && ex is not IOException && ex is not SocketException)
                Write(Protocol.Disabled(reason));
        }
        catch
        {
            // The connection may already be gone.
        }
        try
        {
            _capture.Dispose();
            _plans.Dispose();
            _queue.Complete();
            _stream?.Dispose();
            _socket?.Dispose();
        }
        catch
        {
            // Disabling must not throw.
        }
    }

    public void Dispose() => Fail(null, "Disposed.");

    /// <summary>Exception type, message and the agent method it came from. Never includes parameter values.</summary>
    private static string Describe(Exception? ex)
    {
        if (ex is null)
            return "Unknown failure.";
        var origin = new System.Diagnostics.StackTrace(ex, false).GetFrames()
            .Select(f => f.GetMethod())
            .FirstOrDefault(m => m?.DeclaringType?.Namespace?.StartsWith("EfPlanInspector", StringComparison.Ordinal) == true);
        var where = origin is null ? "" : $" in {origin.DeclaringType!.Name}.{origin.Name}";
        return $"{ex.GetType().FullName}: {ex.Message}{where}";
    }
}

/// <summary>Reads one newline-terminated line as raw bytes. Returns null at end of stream.</summary>
internal static class LineReader
{
    public const int MaxLineBytes = 64 * 1024 * 1024;

    public static byte[]? ReadLine(Stream stream)
    {
        var buffer = new MemoryStream();
        var one = new byte[1];
        while (true)
        {
            var read = stream.Read(one, 0, 1);
            if (read == 0)
                return buffer.Length == 0 ? null : buffer.ToArray();
            if (one[0] == (byte)'\n')
                return buffer.ToArray();
            if (buffer.Length >= MaxLineBytes)
                throw new InvalidDataException("Line too long.");
            buffer.WriteByte(one[0]);
        }
    }
}
