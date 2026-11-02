using System.Globalization;
using System.Text;

namespace EfPlanInspector.Agent.Plans;

/// <summary>
/// T-SQL literals for the fresh-compile wrapper's EXEC fallback. Values come from the app's parameters,
/// so quotes are doubled and every type has an explicit form.
/// </summary>
internal static class LiteralWriter
{
    public static string Write(object? value, string sqlType)
    {
        if (value is null || value is DBNull)
            return "NULL";
        var type = sqlType.ToLowerInvariant();
        switch (value)
        {
            case bool b:
                return b ? "1" : "0";
            case byte or sbyte or short or ushort or int or uint or long or ulong:
                return Convert.ToString(value, CultureInfo.InvariantCulture)!;
            case decimal d:
                return d.ToString(CultureInfo.InvariantCulture);
            case double dbl:
                return "CAST(" + dbl.ToString("R", CultureInfo.InvariantCulture) + "E0 AS float)";
            case float f:
                return "CAST(" + ((double)f).ToString("R", CultureInfo.InvariantCulture) + "E0 AS real)";
            case Guid g:
                return "'" + g.ToString("D") + "'";
            case DateTime dt:
                return "CAST('" + dt.ToString("yyyy-MM-ddTHH:mm:ss.fffffff", CultureInfo.InvariantCulture) + "' AS " + TemporalType(type, "datetime2(7)") + ")";
            case DateTimeOffset dto:
                return "CAST('" + dto.ToString("yyyy-MM-ddTHH:mm:ss.fffffffzzz", CultureInfo.InvariantCulture) + "' AS datetimeoffset(7))";
#if NET6_0_OR_GREATER
            case DateOnly date:
                return "CAST('" + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "' AS date)";
            case TimeOnly time:
                return "CAST('" + time.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture) + "' AS time(7))";
#endif
            case TimeSpan ts:
                return "CAST('" + ts.ToString("c", CultureInfo.InvariantCulture) + "' AS time(7))";
            case byte[] bytes:
                return Hex(bytes);
            case char c:
                return Quote(c.ToString(), Unicode(type));
            case string s:
                return Quote(s, Unicode(type));
            default:
                throw new NotSupportedException($"No literal form for a parameter of type {value.GetType().Name}.");
        }
    }

    private static bool Unicode(string sqlType) =>
        !(sqlType.StartsWith("varchar", StringComparison.Ordinal) || sqlType.StartsWith("char", StringComparison.Ordinal)
          || sqlType == "text");

    private static string Quote(string s, bool unicode) => (unicode ? "N'" : "'") + s.Replace("'", "''") + "'";

    private static string TemporalType(string sqlType, string fallback) =>
        sqlType.StartsWith("datetime2", StringComparison.Ordinal) || sqlType is "datetime" or "smalldatetime" or "date"
            ? sqlType
            : fallback;

    private static string Hex(byte[] bytes)
    {
        var builder = new StringBuilder(2 + bytes.Length * 2).Append("0x");
        foreach (var b in bytes)
            builder.Append(b.ToString("X2", CultureInfo.InvariantCulture));
        return builder.ToString();
    }
}
