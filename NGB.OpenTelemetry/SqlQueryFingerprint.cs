using System.Security.Cryptography;
using System.Text;

namespace NGB.OpenTelemetry;

internal static class SqlQueryFingerprint
{
    // Preserve the existing 24-character grouping key for the sanitized shape.
    private const int FingerprintByteLength = 12;

    public static string Create(string shape)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(shape));
        return Convert.ToHexStringLower(digest.AsSpan(0, FingerprintByteLength));
    }
}
