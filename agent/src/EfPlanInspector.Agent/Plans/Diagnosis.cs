using System.Data;
using System.Data.Common;

namespace EfPlanInspector.Agent.Plans;

/// <summary>History, Tables, Compare and Replay: plan work the user asks for, while the app runs.</summary>
internal static class Diagnosis
{
    /// <summary>The query hash of the plan the app used, or of a fresh compile when nothing is cached.</summary>
    private static (PlanResult Resolved, string? Hash) ResolveHash(PlanSession session, CapturedCommand command)
    {
        var resolved = PlanResolver.Resolve(session, command);
        return (resolved, resolved.Plans.Select(p => p.QueryHash).FirstOrDefault(h => h is not null));
    }

    public static PlanResult History(PlanSession session, CapturedCommand command)
    {
        var (resolved, hash) = ResolveHash(session, command);
        var result = new PlanResult { Permissions = resolved.Permissions };
        if (hash is null)
            return PlanResult.Fail(resolved.Status == PlanStatus.Ok ? PlanStatus.NoPlan : resolved.Status,
                resolved.Message ?? "No query hash is known for this statement, so Query Store can't be searched.");
        if (resolved.Permissions is { ViewDatabaseState: false })
            return PlanResult.Fail(PlanStatus.Permission, Messages.NoQueryStore);

        using var query = session.Resource("QueryStoreHistory");
        PlanSession.AddParameter(query, "@hash", DbType.Binary, Hex.ToBytes(hash), 8);
        using var reader = query.ExecuteReader();

        string? state = null, desired = null, capture = null;
        if (reader.Read())
        {
            state = reader.IsDBNull(0) ? null : reader.GetString(0);
            desired = reader.IsDBNull(1) ? null : reader.GetString(1);
            capture = reader.IsDBNull(2) ? null : reader.GetString(2);
        }
        var history = new History { QueryHash = hash, State = state, DesiredState = desired, CaptureMode = capture };

        reader.NextResult();
        while (reader.Read())
        {
            history.Plans.Add(new HistoryPlan
            {
                PlanId = reader.GetInt64(0),
                QueryId = reader.GetInt64(1),
                QueryPlanHash = Hex.Of(reader.GetValue(2) as byte[]),
                IsForced = reader.GetBoolean(3),
                ForceFailureCount = reader.GetInt64(4),
                LastForceFailureReason = Text(reader, 5),
                ForcingType = Text(reader, 6),
                FirstCompile = reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7),
                LastExecution = reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8),
                CountCompiles = reader.GetInt64(9),
                IsVariant = reader.GetBoolean(10),
                CountExecutions = reader.IsDBNull(11) ? null : reader.GetInt64(11),
                AvgDurationUs = Number(reader, 12),
                AvgCpuUs = Number(reader, 13),
                AvgLogicalReads = Number(reader, 14),
                AvgRows = Number(reader, 15),
            });
        }

        reader.NextResult();
        while (reader.Read())
        {
            history.Intervals.Add(new HistoryInterval(
                reader.GetInt64(0), reader.GetFieldValue<DateTimeOffset>(1), reader.GetFieldValue<DateTimeOffset>(2),
                reader.GetInt64(3), Number(reader, 4), Number(reader, 5)));
        }

        reader.NextResult();
        while (reader.Read())
            history.Hints.Add(new QueryHint(reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2), Text(reader, 3), Text(reader, 4)));

        reader.NextResult();
        while (reader.Read())
            history.Variants.Add(new QueryVariant(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2)));

        result.History = history;
        if (history.Plans.Count == 0)
            result.Notes.Add(state is "OFF" or null ? "Query Store is off in this database." : Messages.NotInQueryStore);
        return result;
    }

    public static PlanResult Tables(PlanSession session, CapturedCommand command)
    {
        var resolved = PlanResolver.Resolve(session, command);
        var plan = resolved.Plans.FirstOrDefault(p => p.Xml.Length > 0);
        if (plan is null)
            return PlanResult.Fail(resolved.Status == PlanStatus.Ok ? PlanStatus.NoPlan : resolved.Status,
                resolved.Message ?? "No plan is available, so the tables it uses are unknown.");

        var database = resolved.Permissions?.Database ?? session.Connection.Database;
        var result = new PlanResult { Permissions = resolved.Permissions, Tables = new List<TableInfo>() };
        foreach (var table in PlanXml.Tables(plan.Xml))
        {
            var info = new TableInfo { Database = table.Database, Schema = table.Schema, Name = table.Table };
            result.Tables.Add(info);
            if (!string.Equals(table.Database, database, StringComparison.OrdinalIgnoreCase))
            {
                info.Error = "This table is in another database, which plan work does not read.";
                continue;
            }
            try
            {
                ReadTable(session, info);
            }
            catch (DbException ex)
            {
                info.Error = Messages.Describe(ex);
            }
        }
        if (result.Tables.Count == 0)
            result.Notes.Add("The plan reads no user tables.");
        return result;
    }

    private static void ReadTable(PlanSession session, TableInfo info)
    {
        using var query = session.Resource("TableInfo");
        PlanSession.AddParameter(query, "@schema", DbType.String, info.Schema, 128);
        PlanSession.AddParameter(query, "@table", DbType.String, info.Name, 128);
        using var reader = query.ExecuteReader();
        if (reader.Read())
            info.RowCount = reader.IsDBNull(1) ? null : Convert.ToInt64(reader.GetValue(1));
        reader.NextResult();
        while (reader.Read())
        {
            info.Indexes.Add(new IndexInfo(
                reader.GetInt32(0), Text(reader, 1), reader.GetString(2), reader.GetBoolean(3), reader.GetBoolean(4), Text(reader, 5),
                Text(reader, 6), Text(reader, 7), Long(reader, 8), Long(reader, 9), Long(reader, 10), Long(reader, 11)));
        }
        reader.NextResult();
        while (reader.Read())
        {
            info.Statistics.Add(new StatisticsInfo(
                reader.GetInt32(0), reader.GetString(1), reader.GetBoolean(2), reader.GetBoolean(3),
                reader.IsDBNull(4) ? null : reader.GetDateTime(4), Long(reader, 5), Long(reader, 6), Long(reader, 7),
                reader.IsDBNull(8) ? null : Convert.ToInt32(reader.GetValue(8))));
        }
    }

    /// <summary>
    /// Runs the query again under SET STATISTICS XML ON for an actual plan. Only on an explicit request,
    /// only for read-only LINQ queries; the classifier refuses anything it isn't sure about.
    /// </summary>
    public static PlanResult Replay(PlanSession session, CapturedCommand command)
    {
        var verdict = ReadOnlyClassifier.Classify(command.Sql, command.Source);
        if (!verdict.Allowed)
            return PlanResult.Fail(PlanStatus.Refused, "Replay refused: " + verdict.Reason);

        var result = new PlanResult();
        session.StatisticsXmlOn();
        try
        {
            using var replay = session.Command(command.Sql);
            foreach (var p in command.Parameters)
                replay.Parameters.Add(PlanSession.CreateParameter(replay, p));
            // Data result sets are skipped with NextResult, never read; only the showplan result set is.
            foreach (var xml in PlanSession.ReadPlans(replay))
            {
                var hashes = PlanXml.QueryHashes(xml);
                if (hashes.Count == 0)
                    continue;
                result.Plans.Add(new PlanEntry { Label = PlanLabels.ActualReplay, QueryHash = hashes[0], Xml = xml });
            }
        }
        finally
        {
            session.StatisticsXmlOff();
        }
        if (result.Plans.Count == 0)
            return PlanResult.Fail(PlanStatus.NoPlan, "SQL Server returned no actual plan.");
        result.Notes.Add("This is a new execution, run on request. Its runtime values are the latest captured ones.");
        return result;
    }

    private static string? Text(DbDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    private static double? Number(DbDataReader r, int i) => r.IsDBNull(i) ? null : Convert.ToDouble(r.GetValue(i));
    private static long? Long(DbDataReader r, int i) => r.IsDBNull(i) ? null : Convert.ToInt64(r.GetValue(i));
}
