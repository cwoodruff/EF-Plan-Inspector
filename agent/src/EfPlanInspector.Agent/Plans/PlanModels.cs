namespace EfPlanInspector.Agent.Plans;

/// <summary>What a plan really is. The label travels with the plan to the UI.</summary>
internal static class PlanLabels
{
    public const string CachedPlan = "CachedPlan";
    public const string LastActualPlan = "LastActualPlan";
    public const string QueryStorePlan = "QueryStorePlan";
    public const string FreshCompile = "FreshCompile";
    public const string ActualReplay = "ActualReplay";
}

/// <summary>Outcome of a plan job as a whole.</summary>
internal static class PlanStatus
{
    public const string Ok = "ok";
    public const string NoPlan = "noPlan";
    public const string Unsupported = "unsupported";
    public const string NotLocal = "notLocal";
    public const string Permission = "permission";
    public const string Refused = "refused";
    public const string AppExited = "appExited";
    public const string Error = "error";
}

internal sealed class PlanStats
{
    public long ExecutionCount { get; init; }
    public long TotalWorkerTimeUs { get; init; }
    public long TotalElapsedTimeUs { get; init; }
    public long TotalLogicalReads { get; init; }
    public long TotalLogicalWrites { get; init; }
    public long TotalPhysicalReads { get; init; }
    public long TotalRows { get; init; }
    public long LastWorkerTimeUs { get; init; }
    public long LastElapsedTimeUs { get; init; }
    public long LastLogicalReads { get; init; }
    public long LastRows { get; init; }
    public long MinElapsedTimeUs { get; init; }
    public long MaxElapsedTimeUs { get; init; }
    public DateTime CreationTime { get; init; }
    public DateTime LastExecutionTime { get; init; }
    public long PlanGeneration { get; init; }
    public int? SetOptions { get; init; }
}

internal sealed class QueryStoreInfo
{
    public long QueryId { get; init; }
    public long PlanId { get; init; }
    public bool IsForced { get; init; }
    public long ForceFailureCount { get; init; }
    public string? LastForceFailureReason { get; init; }
    public string? PlanType { get; init; }
    public DateTimeOffset? FirstCompile { get; init; }
    public DateTimeOffset? LastExecution { get; init; }
    public long CountCompiles { get; init; }
    public bool IsVariant { get; init; }
    public long? CountExecutions { get; init; }
    public double? AvgDurationUs { get; init; }
    public double? AvgCpuUs { get; init; }
    public double? AvgLogicalReads { get; init; }
    public double? AvgRows { get; init; }
    public string? QueryText { get; init; }
}

internal sealed class PlanEntry
{
    public string Label { get; init; } = "";
    public string? QueryHash { get; init; }
    public string? QueryPlanHash { get; init; }
    public string? StatementText { get; init; }
    public string Xml { get; init; } = "";
    public PlanStats? Stats { get; init; }
    public QueryStoreInfo? QueryStore { get; init; }
}

internal sealed class Permissions
{
    public bool ViewServerPerformanceState { get; init; }
    public bool ViewServerState { get; init; }
    public bool ViewDatabaseState { get; init; }
    public bool Showplan { get; init; }
    public bool AlterScopedConfiguration { get; init; }
    public bool LastQueryPlanStats { get; init; }
    public string ProductVersion { get; init; } = "";
    public string Database { get; init; } = "";

    public bool CanReadPlanCache => ViewServerPerformanceState || ViewServerState;
}

internal sealed class PlanResult
{
    public string Status { get; set; } = PlanStatus.Ok;
    public string? Message { get; set; }
    public List<PlanEntry> Plans { get; } = new();
    public List<string> Notes { get; } = new();
    public Permissions? Permissions { get; set; }

    public static PlanResult Fail(string status, string message) => new() { Status = status, Message = message };
}
