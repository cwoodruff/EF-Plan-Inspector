namespace EfPlanInspector.Agent;

/// <summary>Settings passed by the plugin through environment variables.</summary>
internal sealed class AgentConfig
{
    public const string SocketVariable = "EFINSPECTOR_SOCKET";
    public const string TokenVariable = "EFINSPECTOR_TOKEN";
    public const string ProjectRootVariable = "EFINSPECTOR_PROJECT_ROOT";
    public const string RevealParamsVariable = "EFINSPECTOR_REVEAL_PARAMS";
    public const string AllowedHostsVariable = "EFINSPECTOR_ALLOWED_HOSTS";

    public string SocketPath { get; init; } = "";
    public string Token { get; init; } = "";
    public string? ProjectRoot { get; init; }
    public bool RevealParameters { get; init; }
    public IReadOnlyList<string> AllowedHosts { get; init; } = Array.Empty<string>();
    public int QueueCapacity { get; init; } = 10_000;
    public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Returns null when the plugin did not configure the agent, which keeps it disabled.</summary>
    public static AgentConfig? FromEnvironment() => FromValues(Environment.GetEnvironmentVariable);

    public static AgentConfig? FromValues(Func<string, string?> get)
    {
        var socket = get(SocketVariable);
        var token = get(TokenVariable);
        if (string.IsNullOrWhiteSpace(socket) || string.IsNullOrWhiteSpace(token))
            return null;

        var root = get(ProjectRootVariable);
        return new AgentConfig
        {
            SocketPath = socket!,
            Token = token!,
            ProjectRoot = string.IsNullOrWhiteSpace(root) ? null : root,
            RevealParameters = get(RevealParamsVariable) is "1" or "true" or "True",
            AllowedHosts = (get(AllowedHostsVariable) ?? "")
                .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        };
    }
}
