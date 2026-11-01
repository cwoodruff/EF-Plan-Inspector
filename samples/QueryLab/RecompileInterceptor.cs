using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace QueryLab;

/// <summary>Adds OPTION (RECOMPILE) to queries tagged with RecompileTag, the usual way apps opt in to it.</summary>
public class RecompileInterceptor : DbCommandInterceptor
{
    public const string RecompileTag = "recompile";

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        AddHint(command);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        AddHint(command);
        return new ValueTask<InterceptionResult<DbDataReader>>(result);
    }

    private static void AddHint(DbCommand command)
    {
        if (command.CommandText.StartsWith("-- " + RecompileTag, StringComparison.Ordinal))
            command.CommandText += Environment.NewLine + "OPTION (RECOMPILE)";
    }
}
