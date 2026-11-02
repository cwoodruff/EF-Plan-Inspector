using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Reflection;

namespace EfPlanInspector.Agent;

/// <summary>
/// Listens to EF Core's DiagnosticListener. Payload types live in the app's EF assembly, which the hook cannot
/// reference, so their properties are read through cached reflection. ADO.NET base types come from the shared
/// framework and are used directly.
/// </summary>
internal sealed class EfCapture : IObserver<DiagnosticListener>, IDisposable
{
    public const string ListenerName = "Microsoft.EntityFrameworkCore";
    public const string ConnectionOpening = "Microsoft.EntityFrameworkCore.Database.Connection.ConnectionOpening";
    public const string CommandExecuting = "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuting";
    public const string CommandExecuted = "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuted";
    public const string CommandError = "Microsoft.EntityFrameworkCore.Database.Command.CommandError";
    public const string DataReaderDisposing = "Microsoft.EntityFrameworkCore.Database.Command.DataReaderDisposing";

    private const int MinimumEfMajorVersion = 8;
    private const int MaxTracked = 10_000;

    private static readonly HashSet<string> Events = new(StringComparer.Ordinal)
    {
        ConnectionOpening, CommandExecuting, CommandExecuted, CommandError, DataReaderDisposing,
    };

    private readonly CallSiteResolver _callSites;
    private readonly Action<object> _emit;
    private readonly Action<Exception> _fail;
    private readonly ConcurrentDictionary<Guid, CapturedCommand> _pending = new();
    private readonly ConcurrentDictionary<Guid, IReadOnlyList<UserFrame>> _openingFrames = new();
    private readonly ConcurrentDictionary<Assembly, bool> _supportedEf = new();
    private readonly List<IDisposable> _subscriptions = new();
    private readonly object _gate = new();
    private IDisposable? _allListeners;
    private volatile bool _stopped;

    public EfCapture(CallSiteResolver callSites, Action<object> emit, Action<Exception> fail)
    {
        _callSites = callSites;
        _emit = emit;
        _fail = fail;
    }

    /// <summary>Raised for every completed command, before it is queued. Used by the plan worker.</summary>
    public event Action<CapturedCommand, DbCommand>? CommandCompleted;

    public void Start() => _allListeners = DiagnosticListener.AllListeners.Subscribe(this);

    public void OnNext(DiagnosticListener listener)
    {
        try
        {
            if (_stopped || listener.Name != ListenerName)
                return;
            var subscription = listener.Subscribe(new EventObserver(this), name => !_stopped && Events.Contains(name));
            lock (_gate)
                _subscriptions.Add(subscription);
        }
        catch (Exception ex)
        {
            _fail(ex);
        }
    }

    public void OnError(Exception error)
    {
    }

    public void OnCompleted()
    {
    }

    public void Dispose()
    {
        _stopped = true;
        try
        {
            _allListeners?.Dispose();
            lock (_gate)
            {
                foreach (var s in _subscriptions)
                    s.Dispose();
                _subscriptions.Clear();
            }
        }
        catch
        {
            // Unsubscribing must not throw into the app.
        }
        _pending.Clear();
        _openingFrames.Clear();
    }

    private void Handle(string name, object? payload)
    {
        if (_stopped || payload is null)
            return;
        try
        {
            if (!IsSupportedEf(payload))
                return;
            switch (name)
            {
                case ConnectionOpening:
                    OnConnectionOpening(payload);
                    break;
                case CommandExecuting:
                    OnCommandExecuting(payload);
                    break;
                case CommandExecuted:
                    OnCommandFinished(payload, error: null);
                    break;
                case CommandError:
                    OnCommandFinished(payload, Payload.Get(payload, "Exception") as Exception);
                    break;
                case DataReaderDisposing:
                    OnDataReaderDisposing(payload);
                    break;
            }
        }
        catch (Exception ex)
        {
            _fail(ex);
        }
    }

    private bool IsSupportedEf(object payload)
    {
        var assembly = payload.GetType().Assembly;
        return _supportedEf.GetOrAdd(assembly, a => IsSupportedVersion(a.GetName().Version));
    }

    internal static bool IsSupportedVersion(Version? version) => version is not null && version.Major >= MinimumEfMajorVersion;

    private void OnConnectionOpening(object payload)
    {
        if (Payload.Get(payload, "ConnectionId") is not Guid connectionId)
            return;
        var frames = _callSites.Capture();
        if (frames.Count == 0)
            return;
        if (_openingFrames.Count > MaxTracked)
            _openingFrames.Clear();
        _openingFrames[connectionId] = frames;
    }

    private void OnCommandExecuting(object payload)
    {
        if (Payload.Get(payload, "Command") is not DbCommand command || Payload.Get(payload, "CommandId") is not Guid commandId)
            return;

        var captured = Build(payload, command, commandId);
        var frames = _callSites.Capture();
        if (frames.Count > 0)
        {
            captured.Frames = frames;
            captured.CallSiteSource = "CommandExecuting";
        }
        else if (_openingFrames.TryGetValue(captured.ConnectionId, out var opening))
        {
            captured.Frames = opening;
            captured.CallSiteSource = "ConnectionOpening";
        }

        if (_pending.Count > MaxTracked)
            _pending.Clear();
        _pending[commandId] = captured;
    }

    private void OnCommandFinished(object payload, Exception? error)
    {
        if (Payload.Get(payload, "CommandId") is not Guid commandId || Payload.Get(payload, "Command") is not DbCommand command)
            return;
        if (!_pending.TryRemove(commandId, out var captured))
            captured = Build(payload, command, commandId);

        // Interceptors run after CommandExecuting and may change the text, for example to add OPTION (RECOMPILE).
        var sentSql = command.CommandText ?? "";
        if (sentSql != captured.Sql)
        {
            captured.Sql = sentSql;
            captured.SqlHash = SqlHash.Of(sentSql);
        }

        if (Payload.Get(payload, "Duration") is TimeSpan duration)
            captured.DurationMs = duration.TotalMilliseconds;
        if (error is null && Payload.Get(payload, "Result") is int affected)
            captured.RecordsAffected = affected;
        if (error is not null)
            captured.Error = DescribeError(error);

        // The command goes into the queue before plan work starts, so its snapshot always follows it.
        _emit(captured);
        CommandCompleted?.Invoke(captured, command);
    }

    private void OnDataReaderDisposing(object payload)
    {
        if (Payload.Get(payload, "CommandId") is Guid commandId && Payload.Get(payload, "ReadCount") is int readCount)
            _emit(new RowsMessage(commandId, readCount));
    }

    private static CapturedCommand Build(object payload, DbCommand command, Guid commandId)
    {
        var connection = command.Connection;
        var sql = command.CommandText ?? "";
        return new CapturedCommand
        {
            CommandId = commandId,
            ConnectionId = Payload.Get(payload, "ConnectionId") is Guid connectionId ? connectionId : Guid.Empty,
            Sql = sql,
            SqlHash = SqlHash.Of(sql),
            CommandType = command.CommandType.ToString(),
            ExecuteMethod = Payload.Get(payload, "ExecuteMethod")?.ToString() ?? "",
            IsAsync = Payload.Get(payload, "IsAsync") is true,
            Source = Payload.Get(payload, "CommandSource")?.ToString() ?? "Unknown",
            Provider = connection?.GetType().FullName ?? "",
            DataSource = SafeRead(() => connection?.DataSource),
            Database = SafeRead(() => connection?.Database),
            StartedAt = Payload.Get(payload, "StartTime") is DateTimeOffset start ? start : DateTimeOffset.UtcNow,
            LogParameterValues = Payload.Get(payload, "LogParameterValues") is true,
            Parameters = ReadParameters(command),
        };
    }

    private static IReadOnlyList<CapturedParameter> ReadParameters(DbCommand command)
    {
        var count = command.Parameters.Count;
        if (count == 0)
            return Array.Empty<CapturedParameter>();
        var result = new CapturedParameter[count];
        for (var i = 0; i < count; i++)
        {
            var p = command.Parameters[i];
            result[i] = new CapturedParameter
            {
                Name = p.ParameterName,
                DbType = p.DbType.ToString(),
                ProviderType = Payload.Get(p, "SqlDbType")?.ToString(),
                Size = p.Size,
                Precision = p.Precision,
                Scale = p.Scale,
                Direction = p.Direction.ToString(),
                IsNullable = p.IsNullable,
                Value = p.Value,
            };
        }
        return result;
    }

    private static CapturedError DescribeError(Exception error) => new()
    {
        Type = error.GetType().FullName ?? error.GetType().Name,
        Message = error.Message,
        Number = Payload.Get(error, "Number") as int?,
    };

    private static string? SafeRead(Func<string?> read)
    {
        try
        {
            return read();
        }
        catch
        {
            return null;
        }
    }

    private sealed class EventObserver : IObserver<KeyValuePair<string, object?>>
    {
        private readonly EfCapture _owner;

        public EventObserver(EfCapture owner) => _owner = owner;

        public void OnNext(KeyValuePair<string, object?> value) => _owner.Handle(value.Key, value.Value);

        public void OnError(Exception error)
        {
        }

        public void OnCompleted()
        {
        }
    }
}

internal sealed record RowsMessage(Guid CommandId, int ReadCount);

/// <summary>Cached reflection reads of properties on types this assembly cannot reference.</summary>
internal static class Payload
{
    private static readonly ConcurrentDictionary<(Type, string), PropertyInfo?> Properties = new();

    public static object? Get(object target, string name)
    {
        var property = Properties.GetOrAdd((target.GetType(), name),
            key => key.Item1.GetProperty(key.Item2, BindingFlags.Public | BindingFlags.Instance));
        return property?.GetValue(target);
    }
}
