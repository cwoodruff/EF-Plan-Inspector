using System.Text.RegularExpressions;

namespace EfPlanInspector.Agent.Plans;

/// <summary>Turns captured parameter metadata into T-SQL declarations such as "@cat nvarchar(20)".</summary>
internal static class SqlTypeNames
{
    private static readonly Regex ParameterName = new(@"^@[\p{L}_#@][\p{L}\p{N}_#@$]*$", RegexOptions.Compiled);

    public static bool IsSafeName(string name) => name.Length <= 128 && ParameterName.IsMatch(name);

    /// <summary>The declared type, or null when the parameter can't be declared safely.</summary>
    public static string? Declare(CapturedParameter p)
    {
        var provider = (p.ProviderType ?? FromDbType(p.DbType))?.ToLowerInvariant();
        return provider switch
        {
            "nvarchar" => "nvarchar(" + Length(p.Size, 4000) + ")",
            "varchar" => "varchar(" + Length(p.Size, 8000) + ")",
            "nchar" => "nchar(" + Fixed(p.Size, 4000) + ")",
            "char" => "char(" + Fixed(p.Size, 8000) + ")",
            "varbinary" => "varbinary(" + Length(p.Size, 8000) + ")",
            "binary" => "binary(" + Fixed(p.Size, 8000) + ")",
            "decimal" => Decimal(p),
            "datetime2" => "datetime2(" + TimeScale(p.Scale) + ")",
            "datetimeoffset" => "datetimeoffset(" + TimeScale(p.Scale) + ")",
            "time" => "time(" + TimeScale(p.Scale) + ")",
            "int" or "bigint" or "smallint" or "tinyint" or "bit" or "float" or "real" or "money" or "smallmoney"
                or "date" or "datetime" or "smalldatetime" or "uniqueidentifier" or "xml" or "ntext" or "text" or "image" => provider,
            "structured" or "udt" or "variant" or "json" or "vector" or null => null,
            _ => null,
        };
    }

    /// <summary>Size 0 is what SqlClient sends as the type's default length; -1 or too large means max.</summary>
    private static string Length(int size, int max)
    {
        if (size == 0)
            return max.ToString();
        return size > 0 && size <= max ? size.ToString() : "max";
    }

    private static string Fixed(int size, int max) => size > 0 && size <= max ? size.ToString() : "1";

    private static string Decimal(CapturedParameter p)
    {
        var precision = p.Precision > 0 ? p.Precision : (byte)38;
        var scale = p.Precision > 0 ? p.Scale : DecimalScale(p.Value);
        return $"decimal({precision}, {Math.Min(scale, precision)})";
    }

    private static byte DecimalScale(object? value) =>
        value is decimal d ? (byte)((decimal.GetBits(d)[3] >> 16) & 0xFF) : (byte)0;

    private static int TimeScale(byte scale) => scale is > 0 and <= 7 ? scale : 7;

    private static string? FromDbType(string dbType) => dbType switch
    {
        "String" => "nvarchar",
        "AnsiString" => "varchar",
        "StringFixedLength" => "nchar",
        "AnsiStringFixedLength" => "char",
        "Int32" => "int",
        "Int64" => "bigint",
        "Int16" => "smallint",
        "Byte" => "tinyint",
        "Boolean" => "bit",
        "Decimal" or "Currency" => "decimal",
        "Double" => "float",
        "Single" => "real",
        "Guid" => "uniqueidentifier",
        "DateTime" => "datetime",
        "DateTime2" => "datetime2",
        "DateTimeOffset" => "datetimeoffset",
        "Date" => "date",
        "Time" => "time",
        "Binary" => "varbinary",
        "Xml" => "xml",
        _ => null,
    };
}
