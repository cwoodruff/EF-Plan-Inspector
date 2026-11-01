namespace EfPlanInspector.Agent;

internal sealed class CapturedParameter
{
    public string Name { get; init; } = "";
    public string DbType { get; init; } = "";
    public string? ProviderType { get; init; }
    public int Size { get; init; }
    public byte Precision { get; init; }
    public byte Scale { get; init; }
    public string Direction { get; init; } = "Input";
    public bool IsNullable { get; init; }

    /// <summary>The real value. Kept in memory for plan work; never written to a file or a log.</summary>
    public object? Value { get; init; }

    public bool IsDbNull => Value is null || Value is DBNull;
}

internal sealed class CapturedError
{
    public string Type { get; init; } = "";
    public string Message { get; init; } = "";
    public int? Number { get; init; }
}

internal sealed class CapturedCommand
{
    public Guid CommandId { get; init; }
    public Guid ConnectionId { get; init; }
    public string Sql { get; set; } = "";
    public string SqlHash { get; set; } = "";
    public string CommandType { get; init; } = "Text";
    public string ExecuteMethod { get; set; } = "";
    public bool IsAsync { get; init; }
    public string Source { get; init; } = "Unknown";
    public string Provider { get; init; } = "";
    public string? DataSource { get; init; }
    public string? Database { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public double DurationMs { get; set; }
    public int? RecordsAffected { get; set; }
    public bool LogParameterValues { get; init; }
    public IReadOnlyList<CapturedParameter> Parameters { get; init; } = Array.Empty<CapturedParameter>();
    public IReadOnlyList<UserFrame> Frames { get; set; } = Array.Empty<UserFrame>();
    public string CallSiteSource { get; set; } = "None";
    public CapturedError? Error { get; set; }
}
