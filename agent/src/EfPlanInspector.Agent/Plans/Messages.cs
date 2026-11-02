using System.Data.Common;

namespace EfPlanInspector.Agent.Plans;

/// <summary>Readable explanations for the UI. Each says what is missing and what it costs.</summary>
internal static class Messages
{
    public const string NoPlanCache =
        "This login can't read the plan cache, so cached plans and their stats are not shown. " +
        "Grant VIEW SERVER PERFORMANCE STATE (SQL Server 2022 and later) or VIEW SERVER STATE.";
    public const string NoShowplan =
        "This login lacks SHOWPLAN in this database, so statements can't be compiled for a plan. Grant SHOWPLAN.";
    public const string LastQueryPlanStatsOff =
        "LAST_QUERY_PLAN_STATS is off in this database, so the last actual plan isn't available. You can turn it on from the Stats tab.";
    public const string Recompile =
        "The statement uses OPTION (RECOMPILE). SQL Server doesn't keep such plans in the plan cache, so there is no cache row and no cache stats. Query Store still records them.";
    public const string NoCacheRow =
        "The plan cache has no entry for this statement. It may have been evicted or the cache cleared.";
    public const string CacheSkipped = "The plan cache wasn't checked because this login can't read it.";
    public const string NotInQueryStore =
        "Query Store has no plan for this query hash. It may be off or read-only in this database, or the query was filtered out by its capture mode.";
    public const string NoQueryStore = "This login lacks VIEW DATABASE STATE, so Query Store wasn't checked.";
    public const string FreshCompile =
        "This plan is a fresh compile for the latest captured parameter values. It is not the plan that ran.";
    public const string NothingPermitted =
        "This login can't read the plan cache and lacks SHOWPLAN, so no plan can be shown. Grant VIEW SERVER PERFORMANCE STATE or VIEW SERVER STATE, and SHOWPLAN.";
    public const string NoPlanFound = "No plan was found for this statement.";
    public const string NotLocal =
        "Plan features only contact SQL Server on this machine. Add this server to Allowed hosts in Settings > Tools > EF Plan Inspector to allow it.";
    public const string NotSqlServer = "Plans are only available for SQL Server through Microsoft.Data.SqlClient. Capture still works.";
    public const string NoConnection = "The app's connection for this statement is no longer available.";

    /// <summary>A SQL Server error as a sentence, naming the permission when that is the cause.</summary>
    public static string Describe(DbException ex)
    {
        var number = Number(ex);
        return number switch
        {
            297 or 300 => "Permission denied: " + ex.Message + " Plan cache views need VIEW SERVER PERFORMANCE STATE or VIEW SERVER STATE.",
            262 => "Permission denied: " + ex.Message + " Grant SHOWPLAN in this database.",
            229 or 230 => "Permission denied: " + ex.Message,
            5069 or 15151 => "Permission denied: " + ex.Message + " Changing a database scoped configuration needs ALTER ANY DATABASE SCOPED CONFIGURATION.",
            _ => number is null ? ex.Message : $"{ex.Message} (error {number})",
        };
    }

    public static bool IsPermission(DbException ex) => Number(ex) is 297 or 300 or 262 or 229 or 230 or 5069 or 15151;

    public static int? Number(DbException ex) => Payload.Get(ex, "Number") as int?;
}
