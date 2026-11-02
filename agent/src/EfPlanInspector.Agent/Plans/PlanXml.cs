using System.Xml;

namespace EfPlanInspector.Agent.Plans;

/// <summary>Reads what the agent needs from showplan XML. DTDs are refused.</summary>
internal static class PlanXml
{
    public const string Namespace = "http://schemas.microsoft.com/sqlserver/2004/07/showplan";

    public sealed record Statement(string Type, string? Text, string? QueryHash, string? QueryPlanHash);

    public sealed record TableRef(string Database, string Schema, string Table);

    public static IReadOnlyList<Statement> Statements(string xml)
    {
        var result = new List<Statement>();
        using var reader = Create(xml);
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && reader.NamespaceURI == Namespace && reader.LocalName == "StmtSimple")
            {
                result.Add(new Statement(
                    reader.GetAttribute("StatementType") ?? "",
                    reader.GetAttribute("StatementText"),
                    reader.GetAttribute("QueryHash"),
                    reader.GetAttribute("QueryPlanHash")));
            }
        }
        return result;
    }

    /// <summary>Query hashes of statements that have one, skipping wrappers such as EXECUTE PROC.</summary>
    public static IReadOnlyList<string> QueryHashes(string xml) =>
        Statements(xml).Where(s => s.QueryHash is not null).Select(s => s.QueryHash!).Distinct().ToList();

    /// <summary>User tables the plan reads or writes. Temp tables and table variables are left out.</summary>
    public static IReadOnlyList<TableRef> Tables(string xml)
    {
        var result = new List<TableRef>();
        using var reader = Create(xml);
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element || reader.NamespaceURI != Namespace || reader.LocalName != "Object")
                continue;
            var table = reader.GetAttribute("Table");
            var schema = reader.GetAttribute("Schema");
            var database = reader.GetAttribute("Database");
            if (table is null || schema is null || database is null)
                continue;
            if (table.StartsWith("[#", StringComparison.Ordinal) || table.StartsWith("[@", StringComparison.Ordinal) || database == "[tempdb]")
                continue;
            var item = new TableRef(Unquote(database), Unquote(schema), Unquote(table));
            if (!result.Contains(item))
                result.Add(item);
        }
        return result;
    }

    private static string Unquote(string name) =>
        name.StartsWith("[", StringComparison.Ordinal) && name.EndsWith("]", StringComparison.Ordinal)
            ? name.Substring(1, name.Length - 2).Replace("]]", "]")
            : name;

    private static XmlReader Create(string xml) => XmlReader.Create(new StringReader(xml), new XmlReaderSettings
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreWhitespace = true,
    });
}
