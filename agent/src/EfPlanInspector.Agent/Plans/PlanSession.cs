using System.Data;
using System.Data.Common;
using System.Reflection;

namespace EfPlanInspector.Agent.Plans;

/// <summary>
/// One open connection for one plan job. The connection is a clone of the app's own, so it shares the app's
/// pool: session state the job changes (showplan, statistics, temp procedures) must be undone before the
/// connection goes back, or the pool is cleared so no app query ever gets that session.
/// </summary>
internal sealed class PlanSession : IDisposable
{
    public static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(15);

    private readonly DbConnection _connection;
    private bool _setOptionUncertain;
    private bool _tempObjectUncertain;

    private PlanSession(DbConnection connection) => _connection = connection;

    public static PlanSession Open(DbConnection template)
    {
        var clone = (DbConnection)((ICloneable)template).Clone();
        try
        {
            clone.Open();
        }
        catch
        {
            clone.Dispose();
            throw;
        }
        return new PlanSession(clone);
    }

    public DbConnection Connection => _connection;

    public DbCommand Command(string text, CommandType type = CommandType.Text)
    {
        var command = _connection.CreateCommand();
        command.CommandText = text;
        command.CommandType = type;
        command.CommandTimeout = (int)CommandTimeout.TotalSeconds;
        return command;
    }

    public DbCommand Resource(string name) => Command(SqlResources.Get(name));

    public static DbParameter AddParameter(DbCommand command, string name, DbType type, object? value, int size = 0)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = type;
        if (size != 0)
            parameter.Size = size;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
        return parameter;
    }

    /// <summary>A parameter with the captured type, size, precision, scale and real value.</summary>
    public static DbParameter CreateParameter(DbCommand command, CapturedParameter p)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = p.Name;
        if (p.ProviderType is null || !TrySetProviderType(parameter, p.ProviderType))
        {
            if (Enum.TryParse<DbType>(p.DbType, out var dbType))
                parameter.DbType = dbType;
        }
        if (p.Size != 0)
            parameter.Size = p.Size;
        if (p.Precision != 0)
            parameter.Precision = p.Precision;
        if (p.Scale != 0)
            parameter.Scale = p.Scale;
        parameter.Value = p.Value ?? DBNull.Value;
        return parameter;
    }

    private static bool TrySetProviderType(DbParameter parameter, string providerType)
    {
        var property = parameter.GetType().GetProperty("SqlDbType");
        if (property is null || !property.CanWrite || !property.PropertyType.IsEnum)
            return false;
        try
        {
            property.SetValue(parameter, Enum.Parse(property.PropertyType, providerType, ignoreCase: true));
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public void Execute(string resource)
    {
        using var command = Resource(resource);
        command.ExecuteNonQuery();
    }

    /// <summary>Turns SHOWPLAN_XML on and proves it is on. Throws before anything else can run if it isn't.</summary>
    public void ShowplanOn()
    {
        _setOptionUncertain = true;
        Execute("ShowplanOn");
        AfterShowplanOnForTests?.Invoke(this);
        using var probe = Resource("ShowplanConfirm");
        using var reader = probe.ExecuteReader();
        var confirmed = reader.FieldCount == 1
                        && reader.GetName(0).IndexOf("Showplan", StringComparison.OrdinalIgnoreCase) >= 0
                        && reader.Read()
                        && reader.GetValue(0) is string xml
                        && xml.IndexOf("<ShowPlanXML", StringComparison.Ordinal) >= 0;
        if (!confirmed)
            throw new ShowplanNotConfirmedException();
    }

    /// <summary>
    /// Test seam: runs right after SET SHOWPLAN_XML ON. Tests use it to undo the setting and prove that the
    /// confirmation step stops the statement from running. Never set outside tests.
    /// </summary>
    internal static Action<PlanSession>? AfterShowplanOnForTests;

    public void ShowplanOff()
    {
        Execute("ShowplanOff");
        _setOptionUncertain = false;
    }

    public void StatisticsXmlOn()
    {
        _setOptionUncertain = true;
        Execute("StatisticsXmlOn");
    }

    public void StatisticsXmlOff()
    {
        Execute("StatisticsXmlOff");
        _setOptionUncertain = false;
    }

    /// <summary>Marks that a temp object may exist on the session until <see cref="TempObjectRemoved"/> is called.</summary>
    public void TempObjectCreated() => _tempObjectUncertain = true;

    public void TempObjectRemoved() => _tempObjectUncertain = false;

    /// <summary>True while SHOWPLAN_XML or STATISTICS XML may still be on.</summary>
    public bool StateUncertainSetOption => _setOptionUncertain;

    /// <summary>True while a set option or temp object of this job may still be on the session.</summary>
    public bool StateUncertain => _setOptionUncertain || _tempObjectUncertain;

    /// <summary>Every showplan document in every result set. Other result sets are skipped, never read.</summary>
    public static List<string> ReadPlans(DbCommand command)
    {
        var plans = new List<string>();
        using var reader = command.ExecuteReader();
        do
        {
            if (reader.FieldCount != 1 || reader.GetName(0).IndexOf("Showplan", StringComparison.OrdinalIgnoreCase) < 0)
                continue;
            while (reader.Read())
            {
                if (reader.GetValue(0) is string xml)
                    plans.Add(xml);
            }
        }
        while (reader.NextResult());
        return plans;
    }

    public void Dispose()
    {
        try
        {
            if (StateUncertain)
                ClearPool(_connection);
        }
        finally
        {
            _connection.Dispose();
        }
    }

    /// <summary>SqlConnection.ClearPool(connection), through reflection because the agent can't reference SqlClient.</summary>
    private static void ClearPool(DbConnection connection)
    {
        try
        {
            var method = connection.GetType().GetMethod("ClearPool", BindingFlags.Public | BindingFlags.Static, null, new[] { connection.GetType() }, null);
            method?.Invoke(null, new object[] { connection });
        }
        catch
        {
            // Best effort; the connection is disposed either way.
        }
    }
}

internal sealed class ShowplanNotConfirmedException : Exception
{
    public ShowplanNotConfirmedException()
        : base("SET SHOWPLAN_XML ON could not be confirmed, so the statement was not run.")
    {
    }
}
