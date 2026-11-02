using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;

namespace EfPlanInspector.Agent;

internal sealed record UserFrame(string Method, string File, int Line, int Column, bool Approximate = false);

/// <summary>
/// Finds the user's frames on the current stack. The cheap walk without file info runs on every call;
/// file and line are resolved only for code locations not seen before.
/// </summary>
internal sealed class CallSiteResolver
{
    private const int MaxCacheEntries = 50_000;

    private readonly string? _projectRoot;
    private readonly ConcurrentDictionary<FrameKey, UserFrame?> _cache = new();
    private readonly Assembly _ownAssembly = typeof(CallSiteResolver).Assembly;
    private readonly PdbLocator _pdbs = new();

    public CallSiteResolver(string? projectRoot)
    {
        _projectRoot = NormalizeRoot(projectRoot);
    }

    /// <summary>User frames, innermost first.</summary>
    public IReadOnlyList<UserFrame> Capture()
    {
        var fast = new StackTrace(1, false).GetFrames();
        var result = new List<UserFrame>();
        foreach (var frame in fast)
        {
            if (!TryKey(frame, out var key))
                continue;
            if (!_cache.TryGetValue(key, out var known))
                return CaptureSlow();
            if (known is not null)
                result.Add(known);
        }
        return result;
    }

    private IReadOnlyList<UserFrame> CaptureSlow()
    {
        if (_cache.Count > MaxCacheEntries)
            _cache.Clear();

        var result = new List<UserFrame>();
        foreach (var frame in new StackTrace(2, true).GetFrames())
        {
            if (!TryKey(frame, out var key))
                continue;
            var info = _cache.GetOrAdd(key, _ => Describe(frame.GetMethod()!, frame));
            if (info is not null)
                result.Add(info);
        }
        return result;
    }

    /// <summary>
    /// Dynamic methods (compiled expression trees) have no declaring type and throw on MetadataToken;
    /// they are never user code, so they are skipped along with the agent's own frames.
    /// </summary>
    private bool TryKey(StackFrame frame, out FrameKey key)
    {
        key = default;
        var method = frame.GetMethod();
        if (method?.DeclaringType is null)
            return false;
        try
        {
            var module = method.Module;
            if (module.Assembly == _ownAssembly)
                return false;
            key = new FrameKey(module, method.MetadataToken, frame.GetILOffset());
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private UserFrame? Describe(MethodBase method, StackFrame frame)
    {
        var name = FrameNames.Clean(method.DeclaringType?.FullName, method.Name);
        var file = frame.GetFileName();
        if (file is not null)
        {
            return IsUserFile(file, _projectRoot)
                ? new UserFrame(name, file, frame.GetFileLineNumber(), frame.GetFileColumnNumber())
                : null;
        }

        var located = _pdbs.Find(method, frame.GetILOffset());
        if (located is null || !IsUserFile(located.File, _projectRoot))
            return null;
        return new UserFrame(name, located.File, located.Line, located.Column, located.Approximate);
    }

    internal static string? NormalizeRoot(string? root)
    {
        if (string.IsNullOrWhiteSpace(root))
            return null;
        var full = Path.GetFullPath(root!);
        return full.EndsWith(Path.DirectorySeparatorChar) ? full : full + Path.DirectorySeparatorChar;
    }

    /// <summary>A file is user code when it sits under the project root and outside any obj/ or bin/ folder.</summary>
    internal static bool IsUserFile(string file, string? normalizedRoot)
    {
        string full;
        try
        {
            full = Path.GetFullPath(file);
        }
        catch
        {
            return false;
        }

        string relative;
        if (normalizedRoot is null)
        {
            relative = full;
        }
        else
        {
            if (!full.StartsWith(normalizedRoot, HookList.PathComparison))
                return false;
            relative = full.Substring(normalizedRoot.Length);
        }

        var segments = relative.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < segments.Length - 1; i++)
        {
            if (segments[i].Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                segments[i].Equals("bin", StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    private readonly record struct FrameKey(Module Module, int Token, int ILOffset);
}

/// <summary>Turns compiler-generated names such as &lt;GetAll&gt;d__0.MoveNext back into GetAll.</summary>
internal static class FrameNames
{
    private static readonly Regex StateMachine = new(@"^<(?<name>.+)>d(__\d+)?$", RegexOptions.Compiled);
    private static readonly Regex Lambda = new(@"^<(?<name>[^>]*)>b__[\d_]+$", RegexOptions.Compiled);
    private static readonly Regex LocalFunction = new(@"^<(?<outer>[^>]*)>g__(?<name>[^|]+)\|[\d_]+$", RegexOptions.Compiled);
    private static readonly Regex Closure = new(@"^<>c(__DisplayClass[\d_]+)?$", RegexOptions.Compiled);

    public static string Clean(string? declaringTypeFullName, string methodName)
    {
        var typeName = declaringTypeFullName ?? "";
        var genericArgs = typeName.IndexOf('[');
        if (genericArgs >= 0)
            typeName = typeName.Substring(0, genericArgs);
        var segments = typeName.Split('+').Where(s => s.Length > 0).ToList();
        var method = methodName;

        if (method == "MoveNext" && segments.Count > 0)
        {
            var match = StateMachine.Match(LastName(segments[^1]));
            if (match.Success)
            {
                segments.RemoveAt(segments.Count - 1);
                method = match.Groups["name"].Value;
            }
        }

        segments.RemoveAll(s => Closure.IsMatch(LastName(s)));
        method = CleanMethod(method);

        var type = string.Join(".", segments.Select(StripArity));
        return type.Length == 0 ? method : type + "." + method;
    }

    private static string CleanMethod(string method)
    {
        for (var i = 0; i < 4; i++)
        {
            var local = LocalFunction.Match(method);
            if (local.Success)
            {
                method = CleanMethod(local.Groups["outer"].Value) + "." + local.Groups["name"].Value;
                continue;
            }
            var lambda = Lambda.Match(method);
            if (lambda.Success)
            {
                method = lambda.Groups["name"].Value;
                continue;
            }
            var stateMachine = StateMachine.Match(method);
            if (stateMachine.Success)
            {
                method = stateMachine.Groups["name"].Value;
                continue;
            }
            break;
        }
        return method;
    }

    private static string LastName(string segment)
    {
        var dot = segment.LastIndexOf('.');
        return dot < 0 || segment.StartsWith("<", StringComparison.Ordinal) ? segment : segment.Substring(dot + 1);
    }

    private static string StripArity(string segment)
    {
        var tick = segment.IndexOf('`');
        return tick < 0 ? segment : segment.Substring(0, tick);
    }
}
