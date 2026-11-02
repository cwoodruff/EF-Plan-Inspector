using System.Data;
using System.Data.Common;
using System.Globalization;

namespace EfPlanInspector.Agent.Plans;

/// <summary>
/// Finds the plan the app really used, in a fixed order, labeling each result with what it is:
///
/// 1. Command with parameters: plan cache by text (the cached text ends with the command text).
///    Command without parameters: compile under SHOWPLAN_XML for the query hash, then plan cache by hash,
///    because SQL Server may have parameterized the text itself.
/// 2. For each cache row: stats, the statement's plan, the last actual plan when LAST_QUERY_PLAN_STATS is on.
/// 3. No cache row: Query Store by query hash, getting the hash from a fresh compile when needed.
/// 4. Still nothing: the fresh compile itself, labeled as not what ran.
/// </summary>
internal static class PlanResolver
{
    public static Permissions ReadPermissions(PlanSession session)
    {
        using var command = session.Resource("Permissions");
        using var reader = command.ExecuteReader();
        reader.Read();
        return new Permissions
        {
            ViewServerPerformanceState = reader.GetBoolean(0),
            ViewServerState = reader.GetBoolean(1),
            ViewDatabaseState = reader.GetBoolean(2),
            Showplan = reader.GetBoolean(3),
            AlterScopedConfiguration = reader.GetBoolean(4),
            LastQueryPlanStats = reader.GetBoolean(5),
            ProductVersion = reader.IsDBNull(6) ? "" : reader.GetString(6),
            Database = reader.IsDBNull(7) ? "" : reader.GetString(7),
        };
    }

    public static PlanResult Resolve(PlanSession session, CapturedCommand command)
    {
        var permissions = ReadPermissions(session);
        var result = new PlanResult { Permissions = permissions };
        var hasParameters = command.Parameters.Count > 0;
        var recompile = command.Sql.IndexOf("RECOMPILE", StringComparison.OrdinalIgnoreCase) >= 0;

        if (!permissions.CanReadPlanCache)
            result.Notes.Add(Messages.NoPlanCache);
        if (!permissions.Showplan)
            result.Notes.Add(Messages.NoShowplan);

        // 1. Find cache rows.
        FreshCompiler.Result? fresh = null;
        var freshTried = false;
        var rows = new List<CacheRow>();
        if (hasParameters)
        {
            if (permissions.CanReadPlanCache)
            {
                rows.AddRange(CacheByText(session, command.Sql));
                rows.AddRange(PspVariants(session, rows));
            }
        }
        else if (permissions.Showplan)
        {
            fresh = CompileFresh(session, command, result);
            freshTried = true;
            if (fresh is not null && permissions.CanReadPlanCache)
            {
                foreach (var hash in fresh.QueryHashes)
                    rows.AddRange(CacheByHash(session, hash));
            }
        }

        // 2. Cache rows, with the last actual plan where available.
        if (rows.Count > 0)
        {
            foreach (var row in rows)
                result.Plans.Add(row.ToEntry());
            if (permissions.LastQueryPlanStats)
            {
                foreach (var handle in rows.Select(r => r.PlanHandle).Distinct(ByteArrayComparer.Instance))
                {
                    var actual = PlanStats(session, handle);
                    if (actual is null)
                        continue;
                    var first = rows.First(r => ByteArrayComparer.Instance.Equals(r.PlanHandle, handle));
                    result.Plans.Add(new PlanEntry
                    {
                        Label = PlanLabels.LastActualPlan,
                        QueryHash = first.QueryHash,
                        QueryPlanHash = first.QueryPlanHash,
                        StatementText = first.StatementText,
                        Xml = actual,
                        Stats = first.Stats,
                    });
                }
            }
            else
            {
                result.Notes.Add(Messages.LastQueryPlanStatsOff);
            }
            return result;
        }

        result.Notes.Add(recompile ? Messages.Recompile : permissions.CanReadPlanCache ? Messages.NoCacheRow : Messages.CacheSkipped);

        // 3. Query Store by hash.
        if (!freshTried && permissions.Showplan)
            fresh = CompileFresh(session, command, result);
        if (fresh is not null && permissions.ViewDatabaseState)
        {
            foreach (var hash in fresh.QueryHashes)
            {
                var stored = QueryStoreByHash(session, hash);
                if (stored.Count > 0)
                {
                    // The Plan tab shows the newest plan; the History tab lists them all.
                    result.Plans.Add(stored[0]);
                }
            }
            if (result.Plans.Count > 0)
                return result;
            result.Notes.Add(Messages.NotInQueryStore);
        }
        else if (!permissions.ViewDatabaseState)
        {
            result.Notes.Add(Messages.NoQueryStore);
        }

        // 4. The fresh compile.
        if (fresh is not null)
        {
            result.Plans.Add(new PlanEntry
            {
                Label = PlanLabels.FreshCompile,
                QueryHash = fresh.QueryHashes.FirstOrDefault(),
                Xml = fresh.Xml,
            });
            result.Notes.Add(Messages.FreshCompile);
            return result;
        }

        result.Status = permissions.CanReadPlanCache || permissions.Showplan ? PlanStatus.NoPlan : PlanStatus.Permission;
        result.Message = result.Status == PlanStatus.Permission ? Messages.NothingPermitted : Messages.NoPlanFound;
        return result;
    }

    /// <summary>A fresh compile for the latest runtime values. Failures become notes; the lookup goes on.</summary>
    private static FreshCompiler.Result? CompileFresh(PlanSession session, CapturedCommand command, PlanResult result)
    {
        try
        {
            return FreshCompiler.Compile(session, command, command.Parameters);
        }
        catch (PlanUnsupportedException ex)
        {
            result.Notes.Add("Fresh compile not possible: " + ex.Message);
        }
        catch (ShowplanNotConfirmedException ex)
        {
            result.Notes.Add(ex.Message);
        }
        catch (DbException ex)
        {
            result.Notes.Add("SQL Server could not compile the statement: " + Messages.Describe(ex));
        }
        return null;
    }

    internal sealed class CacheRow
    {
        public string? QueryHash { get; init; }
        public string? QueryPlanHash { get; init; }
        public byte[] PlanHandle { get; init; } = Array.Empty<byte>();
        public string? StatementText { get; init; }
        public string? BatchText { get; init; }
        public string? Xml { get; init; }
        public PlanStats Stats { get; init; } = new();

        public PlanEntry ToEntry() => new()
        {
            Label = PlanLabels.CachedPlan,
            QueryHash = QueryHash,
            QueryPlanHash = QueryPlanHash,
            StatementText = StatementText,
            Xml = Xml ?? "",
            Stats = Stats,
        };
    }

    /// <summary>
    /// Parameter Sensitive Plan variants share the dispatcher's query hash, but their cached text has an added
    /// PLAN PER VALUE option, so the text match misses them. They are found by hash.
    /// </summary>
    private static IEnumerable<CacheRow> PspVariants(PlanSession session, List<CacheRow> rows)
    {
        var known = new HashSet<string>(rows.Select(r => Hex.Of(r.PlanHandle) + ":" + r.StatementText));
        foreach (var hash in rows.Select(r => r.QueryHash).Where(h => h is not null).Distinct().ToList())
        {
            foreach (var row in CacheByHash(session, hash!))
            {
                if (row.BatchText?.IndexOf("PLAN PER VALUE", StringComparison.OrdinalIgnoreCase) >= 0
                    && known.Add(Hex.Of(row.PlanHandle) + ":" + row.StatementText))
                    yield return row;
            }
        }
    }

    public static List<CacheRow> CacheByText(PlanSession session, string text)
    {
        using var command = session.Resource("CacheByText");
        PlanSession.AddParameter(command, "@text", DbType.String, text, -1);
        return ReadCacheRows(command);
    }

    public static List<CacheRow> CacheByHash(PlanSession session, string hash)
    {
        using var command = session.Resource("CacheByHash");
        PlanSession.AddParameter(command, "@hash", DbType.Binary, Hex.ToBytes(hash), 8);
        return ReadCacheRows(command);
    }

    private static List<CacheRow> ReadCacheRows(DbCommand command)
    {
        var rows = new List<CacheRow>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new CacheRow
            {
                QueryHash = Hex.Of(reader.GetValue(0) as byte[]),
                QueryPlanHash = Hex.Of(reader.GetValue(1) as byte[]),
                PlanHandle = (byte[])reader.GetValue(2),
                Stats = new PlanStats
                {
                    ExecutionCount = reader.GetInt64(5),
                    TotalWorkerTimeUs = reader.GetInt64(6),
                    TotalElapsedTimeUs = reader.GetInt64(7),
                    TotalLogicalReads = reader.GetInt64(8),
                    TotalLogicalWrites = reader.GetInt64(9),
                    TotalPhysicalReads = reader.GetInt64(10),
                    TotalRows = reader.GetInt64(11),
                    LastWorkerTimeUs = reader.GetInt64(12),
                    LastElapsedTimeUs = reader.GetInt64(13),
                    LastLogicalReads = reader.GetInt64(14),
                    LastRows = reader.GetInt64(15),
                    MinElapsedTimeUs = reader.GetInt64(16),
                    MaxElapsedTimeUs = reader.GetInt64(17),
                    CreationTime = reader.GetDateTime(18),
                    LastExecutionTime = reader.GetDateTime(19),
                    PlanGeneration = reader.IsDBNull(20) ? 0 : reader.GetInt64(20),
                    SetOptions = reader.IsDBNull(21) ? null : reader.GetInt32(21),
                },
                Xml = reader.IsDBNull(22) ? null : reader.GetString(22),
                StatementText = reader.IsDBNull(23) ? null : reader.GetString(23),
                BatchText = reader.IsDBNull(24) ? null : reader.GetString(24),
            });
        }
        return rows;
    }

    private static string? PlanStats(PlanSession session, byte[] handle)
    {
        try
        {
            using var command = session.Resource("PlanStats");
            PlanSession.AddParameter(command, "@handle", DbType.Binary, handle, 64);
            var value = command.ExecuteScalar();
            return value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
        }
        catch (DbException)
        {
            return null;
        }
    }

    public static List<PlanEntry> QueryStoreByHash(PlanSession session, string hash)
    {
        var entries = new List<PlanEntry>();
        using var command = session.Resource("QueryStoreByHash");
        PlanSession.AddParameter(command, "@hash", DbType.Binary, Hex.ToBytes(hash), 8);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new PlanEntry
            {
                Label = PlanLabels.QueryStorePlan,
                QueryHash = Hex.Of(reader.GetValue(2) as byte[]),
                QueryPlanHash = Hex.Of(reader.GetValue(3) as byte[]),
                Xml = reader.IsDBNull(4) ? "" : reader.GetString(4),
                StatementText = reader.IsDBNull(12) ? null : reader.GetString(12),
                QueryStore = new QueryStoreInfo
                {
                    QueryId = reader.GetInt64(0),
                    PlanId = reader.GetInt64(1),
                    IsForced = reader.GetBoolean(5),
                    ForceFailureCount = reader.GetInt64(6),
                    LastForceFailureReason = reader.IsDBNull(7) ? null : reader.GetString(7),
                    PlanType = reader.IsDBNull(8) ? null : reader.GetString(8),
                    FirstCompile = reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9),
                    LastExecution = reader.IsDBNull(10) ? null : reader.GetFieldValue<DateTimeOffset>(10),
                    CountCompiles = reader.GetInt64(11),
                    QueryText = reader.IsDBNull(12) ? null : reader.GetString(12),
                    IsVariant = reader.GetBoolean(13),
                    CountExecutions = reader.IsDBNull(14) ? null : reader.GetInt64(14),
                    AvgDurationUs = reader.IsDBNull(15) ? null : reader.GetDouble(15),
                    AvgCpuUs = reader.IsDBNull(16) ? null : reader.GetDouble(16),
                    AvgLogicalReads = reader.IsDBNull(17) ? null : reader.GetDouble(17),
                    AvgRows = reader.IsDBNull(18) ? null : reader.GetDouble(18),
                },
            });
        }
        return entries;
    }
}

internal static class Hex
{
    public static string? Of(byte[]? bytes) => bytes is null ? null : "0x" + BitConverter.ToString(bytes).Replace("-", "");

    public static byte[] ToBytes(string hex)
    {
        var text = hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? hex.Substring(2) : hex;
        var bytes = new byte[text.Length / 2];
        for (var i = 0; i < bytes.Length; i++)
            bytes[i] = byte.Parse(text.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return bytes;
    }
}

internal sealed class ByteArrayComparer : IEqualityComparer<byte[]>
{
    public static readonly ByteArrayComparer Instance = new();

    public bool Equals(byte[]? x, byte[]? y) => x is not null && y is not null && x.AsSpan().SequenceEqual(y);

    public int GetHashCode(byte[] obj) => obj.Length == 0 ? 0 : obj[0] | (obj[^1] << 8) | (obj.Length << 16);
}
