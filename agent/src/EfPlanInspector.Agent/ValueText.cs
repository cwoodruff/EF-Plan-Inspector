using System.Globalization;
using System.Text;

namespace EfPlanInspector.Agent;

/// <summary>Display text for parameter values sent to the plugin when values are revealed.</summary>
internal static class ValueText
{
    public const int MaxChars = 4096;
    public const int MaxBytes = 2048;

    public static string? Format(object? value)
    {
        switch (value)
        {
            case null:
            case DBNull:
                return null;
            case string s:
                return s.Length > MaxChars ? s.Substring(0, MaxChars) : s;
            case bool b:
                return b ? "true" : "false";
            case DateTime dt:
                return dt.ToString("O", CultureInfo.InvariantCulture);
            case DateTimeOffset dto:
                return dto.ToString("O", CultureInfo.InvariantCulture);
            case TimeSpan ts:
                return ts.ToString("c", CultureInfo.InvariantCulture);
            case byte[] bytes:
                return Hex(bytes);
            case char[] chars:
                return Format(new string(chars));
            case IFormattable formattable:
                return formattable.ToString(null, CultureInfo.InvariantCulture);
            default:
                var text = value.ToString() ?? "";
                return text.Length > MaxChars ? text.Substring(0, MaxChars) : text;
        }
    }

    private static string Hex(byte[] bytes)
    {
        var count = Math.Min(bytes.Length, MaxBytes);
        var builder = new StringBuilder(2 + count * 2);
        builder.Append("0x");
        for (var i = 0; i < count; i++)
            builder.Append(bytes[i].ToString("X2", CultureInfo.InvariantCulture));
        return builder.ToString();
    }
}
