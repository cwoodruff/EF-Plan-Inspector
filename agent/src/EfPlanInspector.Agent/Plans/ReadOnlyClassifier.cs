using System.Text;
using System.Text.RegularExpressions;

namespace EfPlanInspector.Agent.Plans;

/// <summary>
/// Decides whether a command may be replayed for an actual plan. Replay executes the query, so anything that
/// could write is refused, and anything the classifier can't read with confidence is refused too.
/// </summary>
internal static class ReadOnlyClassifier
{
    private static readonly Regex Writing = new(@"\b(INTO|INSERT|UPDATE|DELETE|MERGE|EXEC|EXECUTE|TRUNCATE|DROP|ALTER|CREATE|GRANT|REVOKE|DENY|BULK|OPENROWSET|OPENQUERY|OPENDATASOURCE)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Start = new(@"^\s*(SELECT|WITH)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public sealed record Verdict(bool Allowed, string Reason);

    public static Verdict Classify(string sql, string commandSource)
    {
        if (!string.Equals(commandSource, "LinqQuery", StringComparison.Ordinal))
            return new Verdict(false, "Only LINQ queries can be replayed. This command came from " + commandSource + ".");
        var code = StripLiteralsAndComments(sql);
        if (code is null)
            return new Verdict(false, "The SQL has an unterminated string, identifier or comment.");
        var trimmed = code.Trim().TrimEnd(';').Trim();
        if (trimmed.Contains(';'))
            return new Verdict(false, "Only a single statement can be replayed.");
        if (!Start.IsMatch(trimmed))
            return new Verdict(false, "Only a statement starting with SELECT or WITH can be replayed.");
        var writing = Writing.Match(trimmed);
        if (writing.Success)
            return new Verdict(false, "The statement contains " + writing.Value.ToUpperInvariant() + ", so it might change data.");
        return new Verdict(true, "Read-only single SELECT.");
    }

    /// <summary>
    /// The SQL with string literals, quoted identifiers and comments blanked out. Null when one is unterminated.
    /// </summary>
    internal static string? StripLiteralsAndComments(string sql)
    {
        var result = new StringBuilder(sql.Length);
        var i = 0;
        while (i < sql.Length)
        {
            var c = sql[i];
            var next = i + 1 < sql.Length ? sql[i + 1] : '\0';
            if (c == '-' && next == '-')
            {
                var end = sql.IndexOf('\n', i);
                i = end < 0 ? sql.Length : end;
                result.Append(' ');
            }
            else if (c == '/' && next == '*')
            {
                // T-SQL block comments nest.
                var depth = 0;
                while (i < sql.Length)
                {
                    if (sql[i] == '/' && i + 1 < sql.Length && sql[i + 1] == '*') { depth++; i += 2; }
                    else if (sql[i] == '*' && i + 1 < sql.Length && sql[i + 1] == '/') { depth--; i += 2; if (depth == 0) break; }
                    else i++;
                }
                if (depth != 0)
                    return null;
                result.Append(' ');
            }
            else if (c == '\'' || c == '"' || c == '[')
            {
                var close = c == '[' ? ']' : c;
                i++;
                var closed = false;
                while (i < sql.Length)
                {
                    if (sql[i] == close)
                    {
                        if (i + 1 < sql.Length && sql[i + 1] == close) { i += 2; continue; }
                        i++;
                        closed = true;
                        break;
                    }
                    i++;
                }
                if (!closed)
                    return null;
                result.Append(c == '\'' ? " '' " : " x ");
            }
            else
            {
                result.Append(c);
                i++;
            }
        }
        return result.ToString();
    }
}
