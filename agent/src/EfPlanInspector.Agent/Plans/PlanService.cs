using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Text.Json;

namespace EfPlanInspector.Agent.Plans;

/// <summary>
/// Plan work inside the app. Snapshots each new statement once in the background, because test runs exit
/// quickly, and answers the plugin's requests. All SQL Server work happens here; the plugin has no SQL.
/// </summary>
internal sealed class PlanService : IDisposable
{
    public const string SqlClientConnection = "Microsoft.Data.SqlClient.SqlConnection";
    private const int MaxStatements = 5000;

    private readonly AgentConfig _config;
    private readonly Action<byte[]> _send;
    private readonly ConcurrentDictionary<string, Statement> _statements = new();
    private readonly ConcurrentDictionary<string, DbConnection> _templates = new();
    private readonly ConcurrentDictionary<string, PlanWorker> _workers = new();
    private volatile bool _stopped;

    public PlanService(AgentConfig config, Action<byte[]> send)
    {
        _config = config;
        _send = send;
    }

    /// <summary>The latest execution of a statement, with its real parameter values, kept in memory only.</summary>
    internal sealed record Statement(CapturedCommand Command, string ConnectionKey, string? DataSource);

    /// <summary>Called on the app's thread for every finished command. Must stay cheap.</summary>
    public void OnCommand(CapturedCommand command, DbCommand dbCommand)
    {
        try
        {
            Track(command, dbCommand);
        }
        catch
        {
            // Plan work is optional; a failure here must not stop capture.
        }
    }

    private void Track(CapturedCommand command, DbCommand dbCommand)
    {
        if (_stopped)
            return;
        var connection = dbCommand.Connection;
        var key = command.Provider + "|" + command.DataSource + "|" + command.Database;
        var isNew = !_statements.ContainsKey(command.SqlHash);
        if (_statements.Count >= MaxStatements && isNew)
            return;
        _statements[command.SqlHash] = new Statement(command, key, command.DataSource);

        if (connection is not null && command.Provider == SqlClientConnection && !_templates.ContainsKey(key))
        {
            // A clone keeps the credentials even after SqlClient strips the password from ConnectionString.
            // It is never opened itself; each job opens a clone of it.
            _templates.TryAdd(key, (DbConnection)((ICloneable)connection).Clone());
        }

        if (isNew)
            Schedule(command.SqlHash, null, "snapshot");
    }

    /// <summary>A request from the plugin: {"type":"request","requestId":n,"kind":...,"sqlHash":...}.</summary>
    public void Handle(JsonElement request)
    {
        var requestId = request.TryGetProperty("requestId", out var id) && id.TryGetInt64(out var value) ? value : 0;
        var kind = request.TryGetProperty("kind", out var k) ? k.GetString() ?? "" : "";
        var sqlHash = request.TryGetProperty("sqlHash", out var h) ? h.GetString() ?? "" : "";
        Schedule(sqlHash, requestId, kind);
    }

    private void Schedule(string sqlHash, long? requestId, string kind)
    {
        void Reply(PlanResult result)
        {
            if (_stopped)
                return;
            _send(requestId is null
                ? Protocol.Snapshot(sqlHash, result)
                : Protocol.Response(requestId.Value, kind, sqlHash, result));
        }

        if (!_statements.TryGetValue(sqlHash, out var statement))
        {
            Reply(PlanResult.Fail(PlanStatus.Error, "The agent has no record of this statement."));
            return;
        }
        if (statement.Command.Provider != SqlClientConnection)
        {
            Reply(PlanResult.Fail(PlanStatus.Unsupported, Messages.NotSqlServer));
            return;
        }
        if (!HostGuard.IsAllowed(statement.DataSource, _config.AllowedHosts))
        {
            Reply(PlanResult.Fail(PlanStatus.NotLocal, Messages.NotLocal + " Server: " + statement.DataSource + "."));
            return;
        }
        if (!_templates.TryGetValue(statement.ConnectionKey, out var template))
        {
            Reply(PlanResult.Fail(PlanStatus.Error, Messages.NoConnection));
            return;
        }

        var worker = _workers.GetOrAdd(statement.ConnectionKey, k => new PlanWorker(statement.DataSource + "/" + statement.Command.Database));
        var queued = worker.TryEnqueue(() => Reply(Run(kind, template, statement)));
        if (!queued)
            Reply(PlanResult.Fail(PlanStatus.Error, "Too many plan jobs are waiting; this one was skipped."));
    }

    private static PlanResult Run(string kind, DbConnection template, Statement statement)
    {
        try
        {
            using var session = PlanSession.Open(template);
            return kind switch
            {
                "snapshot" => PlanResolver.Resolve(session, statement.Command),
                "enablePlanStats" => EnablePlanStats(session, statement.Command),
                "compare" => Compare(session, statement.Command),
                "history" => Diagnosis.History(session, statement.Command),
                "tables" => Diagnosis.Tables(session, statement.Command),
                "replay" => Diagnosis.Replay(session, statement.Command),
                _ => PlanResult.Fail(PlanStatus.Unsupported, "Unknown request: " + kind),
            };
        }
        catch (DbException ex)
        {
            return PlanResult.Fail(Messages.IsPermission(ex) ? PlanStatus.Permission : PlanStatus.Error, Messages.Describe(ex));
        }
        catch (PlanUnsupportedException ex)
        {
            return PlanResult.Fail(PlanStatus.Unsupported, ex.Message);
        }
        catch (Exception ex)
        {
            return PlanResult.Fail(PlanStatus.Error, ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>
    /// The plan the app used beside a fresh compile for the latest runtime values. Needs the app alive,
    /// because the values only exist in its memory.
    /// </summary>
    private static PlanResult Compare(PlanSession session, CapturedCommand command)
    {
        var result = PlanResolver.Resolve(session, command);
        result.Plans.RemoveAll(p => p.Label == PlanLabels.FreshCompile);
        result.Notes.Remove(Messages.FreshCompile);
        try
        {
            var fresh = FreshCompiler.Compile(session, command, command.Parameters);
            result.Plans.Add(new PlanEntry { Label = PlanLabels.FreshCompile, QueryHash = fresh.QueryHashes.FirstOrDefault(), Xml = fresh.Xml });
            result.Status = PlanStatus.Ok;
            result.Message = null;
        }
        catch (PlanUnsupportedException ex)
        {
            result.Notes.Add("Fresh compile not possible: " + ex.Message);
        }
        catch (ShowplanNotConfirmedException ex)
        {
            result.Status = PlanStatus.Refused;
            result.Message = ex.Message;
        }
        catch (DbException ex)
        {
            result.Notes.Add("SQL Server could not compile the statement: " + Messages.Describe(ex));
            if (Messages.IsPermission(ex))
                result.Status = PlanStatus.Permission;
        }
        return result;
    }

    /// <summary>Only on an explicit request from the user in the plugin.</summary>
    private static PlanResult EnablePlanStats(PlanSession session, CapturedCommand command)
    {
        session.Execute("EnableLastQueryPlanStats");
        return PlanResolver.Resolve(session, command);
    }

    /// <summary>Waits for queued and running jobs, so a quickly exiting app still sends its snapshots.</summary>
    public void WaitIdle(TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < timeout && _workers.Values.Any(w => !w.IsIdle))
            Thread.Sleep(10);
    }

    public void Dispose()
    {
        _stopped = true;
        foreach (var worker in _workers.Values)
            worker.Dispose();
        foreach (var template in _templates.Values)
            template.Dispose();
    }
}
