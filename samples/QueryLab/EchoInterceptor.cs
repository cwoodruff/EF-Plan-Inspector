using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace QueryLab;

/// <summary>
/// For tests only, when QUERYLAB_ECHO_SQL=1: writes the text and parameters of every executed command to
/// stderr, so the integration tests can compare them with what the agent captured.
/// </summary>
public class EchoInterceptor : DbCommandInterceptor
{
    public const string Variable = "QUERYLAB_ECHO_SQL";
    public const string Prefix = "querylab-echo ";
    private static readonly object Gate = new();

    public static bool Enabled => Environment.GetEnvironmentVariable(Variable) == "1";

    public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
    {
        Echo(command);
        return result;
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
        Echo(command);
        return new ValueTask<DbDataReader>(result);
    }

    public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
    {
        Echo(command);
        return result;
    }

    public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        Echo(command);
        return new ValueTask<int>(result);
    }

    public override object? ScalarExecuted(DbCommand command, CommandExecutedEventData eventData, object? result)
    {
        Echo(command);
        return result;
    }

    public override ValueTask<object?> ScalarExecutedAsync(DbCommand command, CommandExecutedEventData eventData, object? result, CancellationToken cancellationToken = default)
    {
        Echo(command);
        return new ValueTask<object?>(result);
    }

    public override void CommandFailed(DbCommand command, CommandErrorEventData eventData) => Echo(command);

    public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        Echo(command);
        return Task.CompletedTask;
    }

    private static void Echo(DbCommand command)
    {
        var line = JsonSerializer.Serialize(new
        {
            sql = command.CommandText,
            parameters = command.Parameters.Cast<DbParameter>().Select(p => new
            {
                name = p.ParameterName,
                value = p.Value is null or DBNull ? null : Convert.ToString(p.Value, CultureInfo.InvariantCulture),
            }),
        });
        lock (Gate)
            Console.Error.WriteLine(Prefix + line);
    }
}
