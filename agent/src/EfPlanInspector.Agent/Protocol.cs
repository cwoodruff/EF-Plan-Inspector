using System.Buffers;
using System.Text;
using System.Text.Json;

namespace EfPlanInspector.Agent;

/// <summary>
/// Newline-delimited JSON messages. See docs/protocol.md. Every message is one JSON object with a "type" field.
/// </summary>
internal static class Protocol
{
    public const int Version = 1;

    public static byte[] Hello(string token, int pid, string processName, string runtime, DateTimeOffset startedAt) =>
        Line(w =>
        {
            w.WriteString("type", "hello");
            w.WriteNumber("protocol", Version);
            w.WriteString("token", token);
            w.WriteString("agentVersion", AgentVersion);
            w.WriteNumber("pid", pid);
            w.WriteString("processName", Safe(processName));
            w.WriteString("runtime", Safe(runtime));
            w.WriteString("startedAt", startedAt.UtcDateTime.ToString("O"));
        });

    public static byte[] Command(CapturedCommand c, bool revealValues) =>
        Line(w =>
        {
            w.WriteString("type", "command");
            w.WriteString("commandId", c.CommandId.ToString());
            w.WriteString("connectionId", c.ConnectionId.ToString());
            w.WriteString("sqlHash", c.SqlHash);
            w.WriteString("sql", Safe(c.Sql));
            w.WriteString("commandType", c.CommandType);
            w.WriteString("executeMethod", c.ExecuteMethod);
            w.WriteBoolean("isAsync", c.IsAsync);
            w.WriteString("source", c.Source);
            w.WriteString("provider", c.Provider);
            WriteNullableString(w, "dataSource", c.DataSource);
            WriteNullableString(w, "database", c.Database);
            w.WriteString("startedAt", c.StartedAt.UtcDateTime.ToString("O"));
            w.WriteNumber("durationMs", Math.Round(c.DurationMs, 3));
            if (c.RecordsAffected is { } affected)
                w.WriteNumber("recordsAffected", affected);
            else
                w.WriteNull("recordsAffected");
            w.WriteBoolean("logParameterValues", c.LogParameterValues);
            w.WriteBoolean("valuesRevealed", revealValues);

            w.WriteStartArray("parameters");
            foreach (var p in c.Parameters)
            {
                w.WriteStartObject();
                w.WriteString("name", Safe(p.Name));
                w.WriteString("dbType", p.DbType);
                WriteNullableString(w, "providerType", p.ProviderType);
                w.WriteNumber("size", p.Size);
                w.WriteNumber("precision", p.Precision);
                w.WriteNumber("scale", p.Scale);
                w.WriteString("direction", p.Direction);
                w.WriteBoolean("isNull", p.IsDbNull);
                if (revealValues)
                    WriteNullableString(w, "value", ValueText.Format(p.Value) is { } text ? Safe(text) : null);
                else
                    w.WriteBoolean("masked", true);
                w.WriteEndObject();
            }
            w.WriteEndArray();

            w.WriteStartArray("frames");
            foreach (var f in c.Frames)
            {
                w.WriteStartObject();
                w.WriteString("method", Safe(f.Method));
                w.WriteString("file", Safe(f.File));
                w.WriteNumber("line", f.Line);
                w.WriteNumber("column", f.Column);
                w.WriteBoolean("approximate", f.Approximate);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteString("callSiteSource", c.CallSiteSource);

            if (c.Error is { } error)
            {
                w.WriteStartObject("error");
                w.WriteString("type", error.Type);
                w.WriteString("message", Safe(error.Message));
                if (error.Number is { } number)
                    w.WriteNumber("number", number);
                else
                    w.WriteNull("number");
                w.WriteEndObject();
            }
            else
            {
                w.WriteNull("error");
            }
        });

    /// <summary>
    /// EF's ReadCount counts calls to Read, including the last one that returns false, so a reader read to
    /// the end has ReadCount = rows + 1. The reader is already closed at DataReaderDisposing, so the agent
    /// can't tell whether the app stopped early; rows assumes it didn't.
    /// </summary>
    public static byte[] Rows(Guid commandId, int readCount) =>
        Line(w =>
        {
            w.WriteString("type", "rows");
            w.WriteString("commandId", commandId.ToString());
            w.WriteNumber("rows", Math.Max(readCount - 1, 0));
            w.WriteNumber("readCount", readCount);
        });

    public static byte[] Dropped(long total) =>
        Line(w =>
        {
            w.WriteString("type", "dropped");
            w.WriteNumber("count", total);
        });

    public static byte[] Disabled(string reason) =>
        Line(w =>
        {
            w.WriteString("type", "disabled");
            w.WriteString("reason", Safe(reason));
        });

    /// <summary>Background plan snapshot for a statement, sent once after its first execution.</summary>
    public static byte[] Snapshot(string sqlHash, Plans.PlanResult result) =>
        Line(w =>
        {
            w.WriteString("type", "snapshot");
            w.WriteString("sqlHash", sqlHash);
            WritePlanResult(w, result);
        });

    /// <summary>Answer to a plugin request.</summary>
    public static byte[] Response(long requestId, string kind, string sqlHash, Plans.PlanResult result) =>
        Line(w =>
        {
            w.WriteString("type", "response");
            w.WriteNumber("requestId", requestId);
            w.WriteString("kind", kind);
            w.WriteString("sqlHash", sqlHash);
            WritePlanResult(w, result);
        });

    private static void WritePlanResult(Utf8JsonWriter w, Plans.PlanResult r)
    {
        w.WriteStartObject("result");
        w.WriteString("status", r.Status);
        WriteNullableString(w, "message", r.Message);
        w.WriteStartArray("notes");
        foreach (var note in r.Notes)
            w.WriteStringValue(Safe(note));
        w.WriteEndArray();
        if (r.Permissions is { } p)
        {
            w.WriteStartObject("permissions");
            w.WriteBoolean("viewServerPerformanceState", p.ViewServerPerformanceState);
            w.WriteBoolean("viewServerState", p.ViewServerState);
            w.WriteBoolean("viewDatabaseState", p.ViewDatabaseState);
            w.WriteBoolean("showplan", p.Showplan);
            w.WriteBoolean("alterScopedConfiguration", p.AlterScopedConfiguration);
            w.WriteBoolean("lastQueryPlanStats", p.LastQueryPlanStats);
            w.WriteString("productVersion", p.ProductVersion);
            w.WriteString("database", Safe(p.Database));
            w.WriteEndObject();
        }
        else
        {
            w.WriteNull("permissions");
        }
        w.WriteStartArray("plans");
        foreach (var plan in r.Plans)
        {
            w.WriteStartObject();
            w.WriteString("label", plan.Label);
            WriteNullableString(w, "queryHash", plan.QueryHash);
            WriteNullableString(w, "queryPlanHash", plan.QueryPlanHash);
            WriteNullableString(w, "statementText", plan.StatementText);
            w.WriteString("xml", Safe(plan.Xml));
            if (plan.Stats is { } s)
            {
                w.WriteStartObject("stats");
                w.WriteNumber("executionCount", s.ExecutionCount);
                w.WriteNumber("totalWorkerTimeUs", s.TotalWorkerTimeUs);
                w.WriteNumber("totalElapsedTimeUs", s.TotalElapsedTimeUs);
                w.WriteNumber("totalLogicalReads", s.TotalLogicalReads);
                w.WriteNumber("totalLogicalWrites", s.TotalLogicalWrites);
                w.WriteNumber("totalPhysicalReads", s.TotalPhysicalReads);
                w.WriteNumber("totalRows", s.TotalRows);
                w.WriteNumber("lastWorkerTimeUs", s.LastWorkerTimeUs);
                w.WriteNumber("lastElapsedTimeUs", s.LastElapsedTimeUs);
                w.WriteNumber("lastLogicalReads", s.LastLogicalReads);
                w.WriteNumber("lastRows", s.LastRows);
                w.WriteNumber("minElapsedTimeUs", s.MinElapsedTimeUs);
                w.WriteNumber("maxElapsedTimeUs", s.MaxElapsedTimeUs);
                w.WriteString("creationTime", s.CreationTime.ToString("yyyy-MM-ddTHH:mm:ss.fff"));
                w.WriteString("lastExecutionTime", s.LastExecutionTime.ToString("yyyy-MM-ddTHH:mm:ss.fff"));
                w.WriteNumber("planGeneration", s.PlanGeneration);
                if (s.SetOptions is { } options)
                    w.WriteNumber("setOptions", options);
                else
                    w.WriteNull("setOptions");
                w.WriteEndObject();
            }
            else
            {
                w.WriteNull("stats");
            }
            if (plan.QueryStore is { } q)
            {
                w.WriteStartObject("queryStore");
                w.WriteNumber("queryId", q.QueryId);
                w.WriteNumber("planId", q.PlanId);
                w.WriteBoolean("isForced", q.IsForced);
                w.WriteNumber("forceFailureCount", q.ForceFailureCount);
                WriteNullableString(w, "lastForceFailureReason", q.LastForceFailureReason);
                WriteNullableString(w, "planType", q.PlanType);
                WriteNullableString(w, "firstCompile", q.FirstCompile?.ToString("O"));
                WriteNullableString(w, "lastExecution", q.LastExecution?.ToString("O"));
                w.WriteNumber("countCompiles", q.CountCompiles);
                w.WriteBoolean("isVariant", q.IsVariant);
                WriteNullableNumber(w, "countExecutions", q.CountExecutions);
                WriteNullableNumber(w, "avgDurationUs", q.AvgDurationUs);
                WriteNullableNumber(w, "avgCpuUs", q.AvgCpuUs);
                WriteNullableNumber(w, "avgLogicalReads", q.AvgLogicalReads);
                WriteNullableNumber(w, "avgRows", q.AvgRows);
                w.WriteEndObject();
            }
            else
            {
                w.WriteNull("queryStore");
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();
        WriteHistory(w, r.History);
        WriteTables(w, r.Tables);
        w.WriteEndObject();
    }

    private static void WriteHistory(Utf8JsonWriter w, Plans.History? h)
    {
        if (h is null)
        {
            w.WriteNull("history");
            return;
        }
        w.WriteStartObject("history");
        w.WriteString("queryHash", h.QueryHash);
        WriteNullableString(w, "state", h.State);
        WriteNullableString(w, "desiredState", h.DesiredState);
        WriteNullableString(w, "captureMode", h.CaptureMode);
        w.WriteStartArray("plans");
        foreach (var p in h.Plans)
        {
            w.WriteStartObject();
            w.WriteNumber("planId", p.PlanId);
            w.WriteNumber("queryId", p.QueryId);
            WriteNullableString(w, "queryPlanHash", p.QueryPlanHash);
            w.WriteBoolean("isForced", p.IsForced);
            w.WriteNumber("forceFailureCount", p.ForceFailureCount);
            WriteNullableString(w, "lastForceFailureReason", p.LastForceFailureReason);
            WriteNullableString(w, "forcingType", p.ForcingType);
            WriteNullableString(w, "firstCompile", p.FirstCompile?.ToString("O"));
            WriteNullableString(w, "lastExecution", p.LastExecution?.ToString("O"));
            w.WriteNumber("countCompiles", p.CountCompiles);
            w.WriteBoolean("isVariant", p.IsVariant);
            WriteNullableNumber(w, "countExecutions", p.CountExecutions);
            WriteNullableNumber(w, "avgDurationUs", p.AvgDurationUs);
            WriteNullableNumber(w, "avgCpuUs", p.AvgCpuUs);
            WriteNullableNumber(w, "avgLogicalReads", p.AvgLogicalReads);
            WriteNullableNumber(w, "avgRows", p.AvgRows);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("intervals");
        foreach (var i in h.Intervals)
        {
            w.WriteStartObject();
            w.WriteNumber("planId", i.PlanId);
            w.WriteString("start", i.Start.ToString("O"));
            w.WriteString("end", i.End.ToString("O"));
            w.WriteNumber("executions", i.Executions);
            WriteNullableNumber(w, "avgDurationUs", i.AvgDurationUs);
            WriteNullableNumber(w, "avgLogicalReads", i.AvgLogicalReads);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("hints");
        foreach (var hint in h.Hints)
        {
            w.WriteStartObject();
            w.WriteNumber("queryId", hint.QueryId);
            w.WriteString("text", Safe(hint.Text));
            w.WriteNumber("failureCount", hint.FailureCount);
            WriteNullableString(w, "lastFailureReason", hint.LastFailureReason);
            WriteNullableString(w, "source", hint.Source);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("variants");
        foreach (var v in h.Variants)
        {
            w.WriteStartObject();
            w.WriteNumber("variantQueryId", v.VariantQueryId);
            w.WriteNumber("parentQueryId", v.ParentQueryId);
            w.WriteNumber("dispatcherPlanId", v.DispatcherPlanId);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    private static void WriteTables(Utf8JsonWriter w, List<Plans.TableInfo>? tables)
    {
        if (tables is null)
        {
            w.WriteNull("tables");
            return;
        }
        w.WriteStartArray("tables");
        foreach (var t in tables)
        {
            w.WriteStartObject();
            w.WriteString("database", Safe(t.Database));
            w.WriteString("schema", Safe(t.Schema));
            w.WriteString("name", Safe(t.Name));
            WriteNullableNumber(w, "rowCount", t.RowCount);
            WriteNullableString(w, "error", t.Error);
            w.WriteStartArray("indexes");
            foreach (var i in t.Indexes)
            {
                w.WriteStartObject();
                w.WriteNumber("indexId", i.IndexId);
                WriteNullableString(w, "name", i.Name);
                w.WriteString("type", i.Type);
                w.WriteBoolean("isUnique", i.IsUnique);
                w.WriteBoolean("isPrimaryKey", i.IsPrimaryKey);
                WriteNullableString(w, "filter", i.Filter);
                WriteNullableString(w, "keyColumns", i.KeyColumns);
                WriteNullableString(w, "includedColumns", i.IncludedColumns);
                WriteNullableNumber(w, "seeks", i.Seeks);
                WriteNullableNumber(w, "scans", i.Scans);
                WriteNullableNumber(w, "lookups", i.Lookups);
                WriteNullableNumber(w, "updates", i.Updates);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteStartArray("statistics");
            foreach (var s in t.Statistics)
            {
                w.WriteStartObject();
                w.WriteNumber("statsId", s.StatsId);
                w.WriteString("name", Safe(s.Name));
                w.WriteBoolean("autoCreated", s.AutoCreated);
                w.WriteBoolean("userCreated", s.UserCreated);
                WriteNullableString(w, "lastUpdated", s.LastUpdated?.ToString("yyyy-MM-ddTHH:mm:ss"));
                WriteNullableNumber(w, "rows", s.Rows);
                WriteNullableNumber(w, "rowsSampled", s.RowsSampled);
                WriteNullableNumber(w, "modificationCounter", s.ModificationCounter);
                WriteNullableNumber(w, "steps", s.Steps);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private static void WriteNullableNumber(Utf8JsonWriter w, string name, double? value)
    {
        if (value is { } v)
            w.WriteNumber(name, Math.Round(v, 3));
        else
            w.WriteNull(name);
    }

    private static void WriteNullableNumber(Utf8JsonWriter w, string name, long? value)
    {
        if (value is { } v)
            w.WriteNumber(name, v);
        else
            w.WriteNull(name);
    }

    public static string AgentVersion => typeof(Protocol).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    private static byte[] Line(Action<Utf8JsonWriter> body)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            body(writer);
            writer.WriteEndObject();
        }
        var bytes = new byte[buffer.WrittenCount + 1];
        buffer.WrittenSpan.CopyTo(bytes);
        bytes[^1] = (byte)'\n';
        return bytes;
    }

    private static void WriteNullableString(Utf8JsonWriter w, string name, string? value)
    {
        if (value is null)
            w.WriteNull(name);
        else
            w.WriteString(name, Safe(value));
    }

    /// <summary>Replaces lone UTF-16 surrogates, which JSON cannot carry, with U+FFFD.</summary>
    internal static string Safe(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                i++;
                continue;
            }
            if (char.IsSurrogate(c))
                return Repair(value);
        }
        return value;
    }

    private static string Repair(string value)
    {
        var builder = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                builder.Append(c).Append(value[i + 1]);
                i++;
            }
            else
            {
                builder.Append(char.IsSurrogate(c) ? '�' : c);
            }
        }
        return builder.ToString();
    }
}
