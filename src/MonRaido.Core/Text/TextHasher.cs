using System.Security.Cryptography;
using System.Text;

namespace MonRaido.Core.Text;

public static class TextHasher
{
    public static string ComputeSha256Hex(string input)
    {
        var bytes = Encoding.UTF8.GetBytes(input ?? string.Empty);
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexStringLower(hash);
    }

    public static string CreateEntryId(string sourceFile, string key)
    {
        var normalizedFile = (sourceFile ?? string.Empty).Replace('\\', '/').Trim();
        var raw = $"{normalizedFile}::{key}";
        return ComputeSha256Hex(raw)[..16];
    }
}
