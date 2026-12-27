using System.Security.Cryptography;
using System.Text;

namespace NGB.OpenTelemetry;

internal static class SqlQueryFingerprint
{
    // Group by exact command text, independently of the values bound to its parameters.
    private const int FingerprintByteLength = 12;

    public static string Create(string commandText)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(commandText));
        return Convert.ToHexStringLower(digest.AsSpan(0, FingerprintByteLength));
    }
}
