using System.Data;
using System.Data.Common;

namespace EfPlanInspector.Agent.Plans;

/// <summary>
/// Compiles a command fresh for chosen parameter values without running it.
///
/// Commands with parameters go into a temporary procedure, CREATE PROCEDURE #x @p type AS &lt;sql&gt;, which is
/// then called under SET SHOWPLAN_XML ON: first as an RPC with typed parameters, then, if that returns no plan,
/// as a literal EXEC. Commands without parameters are compiled directly under showplan.
///
/// Safety: showplan must be confirmed on before the call. If it isn't, nothing runs. Showplan is turned off
/// and the procedure dropped in finally; if either fails, the session's pool is cleared.
/// </summary>
internal static class FreshCompiler
{
    public sealed record Result(string Xml, IReadOnlyList<string> QueryHashes, string Method);

    public static Result Compile(PlanSession session, CapturedCommand command, IReadOnlyList<CapturedParameter> values)
    {
        if (values.Count == 0)
            return CompileDirect(session, command.Sql);

        var declarations = new List<string>();
        foreach (var p in values)
        {
            if (!SqlTypeNames.IsSafeName(p.Name))
                throw new PlanUnsupportedException($"Parameter name {p.Name} can't be declared in a procedure.");
            if (!p.Direction.Equals("Input", StringComparison.OrdinalIgnoreCase))
                throw new PlanUnsupportedException($"Parameter {p.Name} is {p.Direction}; only input parameters can be compiled fresh.");
            var type = SqlTypeNames.Declare(p) ?? throw new PlanUnsupportedException($"Parameter {p.Name} has type {p.ProviderType ?? p.DbType}, which can't be declared.");
            declarations.Add(p.Name + " " + type);
        }

        // The name is ours: a fixed prefix and a GUID. The body is the app's own command text, unchanged.
        var name = "#efpi_" + Guid.NewGuid().ToString("N");
        session.TempObjectCreated();
        using (var create = session.Command("CREATE PROCEDURE " + name + " " + string.Join(", ", declarations) + " AS " + command.Sql))
            create.ExecuteNonQuery();
        try
        {
            session.ShowplanOn();
            try
            {
                var plan = CallAsRpc(session, name, values);
                if (plan is not null)
                    return plan;
                return CallAsLiteralExec(session, name, values, declarations)
                       ?? throw new PlanUnsupportedException("SQL Server returned no plan for the fresh compile.");
            }
            finally
            {
                TryShowplanOff(session);
            }
        }
        finally
        {
            // With showplan still on, DROP would only be compiled; the session then stays marked and its
            // pool is cleared when the session is disposed.
            if (!session.StateUncertainSetOption)
            {
                try
                {
                    using var drop = session.Command("DROP PROCEDURE " + name);
                    drop.ExecuteNonQuery();
                    session.TempObjectRemoved();
                }
                catch (DbException)
                {
                    // Leave the session marked; the original error matters more.
                }
            }
        }
    }

    /// <summary>Turns showplan off without hiding the error that got us here. A failure leaves the session marked.</summary>
    private static void TryShowplanOff(PlanSession session)
    {
        try
        {
            session.ShowplanOff();
        }
        catch (DbException)
        {
        }
    }

    private static Result CompileDirect(PlanSession session, string sql)
    {
        session.ShowplanOn();
        try
        {
            using var command = session.Command(sql);
            var plans = PlanSession.ReadPlans(command);
            return Pick(plans, "showplan") ?? throw new PlanUnsupportedException("SQL Server returned no plan for the statement.");
        }
        finally
        {
            TryShowplanOff(session);
        }
    }

    private static Result? CallAsRpc(PlanSession session, string name, IReadOnlyList<CapturedParameter> values)
    {
        using var call = session.Command(name, CommandType.StoredProcedure);
        foreach (var p in values)
            call.Parameters.Add(PlanSession.CreateParameter(call, p));
        return Pick(PlanSession.ReadPlans(call), "rpc");
    }

    private static Result? CallAsLiteralExec(PlanSession session, string name, IReadOnlyList<CapturedParameter> values, IReadOnlyList<string> declarations)
    {
        var arguments = values.Select((p, i) => p.Name + " = " + LiteralWriter.Write(p.Value, declarations[i].Substring(p.Name.Length + 1)));
        using var call = session.Command("EXEC " + name + " " + string.Join(", ", arguments));
        return Pick(PlanSession.ReadPlans(call), "exec");
    }

    /// <summary>The first document that has a statement with a QueryHash, not just the EXECUTE PROC wrapper.</summary>
    private static Result? Pick(IEnumerable<string> plans, string method)
    {
        foreach (var xml in plans)
        {
            var hashes = PlanXml.QueryHashes(xml);
            if (hashes.Count > 0)
                return new Result(xml, hashes, method);
        }
        return null;
    }
}

/// <summary>The command can't be handled by this kind of plan work. Reported to the UI as unsupported.</summary>
internal sealed class PlanUnsupportedException : Exception
{
    public PlanUnsupportedException(string message)
        : base(message)
    {
    }
}
