using System.Security.Cryptography;
using System.Text;

namespace EfPlanInspector.Agent;

/// <summary>Stable group key for a command: the first 16 hex digits of SHA-256 over the exact UTF-8 text.</summary>
internal static class SqlHash
{
    public static string Of(string sql)
    {
        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(sql));
        var builder = new StringBuilder(16);
        for (var i = 0; i < 8; i++)
            builder.Append(hash[i].ToString("x2"));
        return builder.ToString();
    }
}
