using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace NGB.OpenTelemetry.Http;

/// <summary>Only selected request data may leave the process. Never export a partial or invalid payload.</summary>
internal static class HttpPayload
{
    private const int MaxQueryLength = 4096;
    private const int MaxJsonDepth = 16;
    private const string Redacted = "[REDACTED]";

    private static readonly JavaScriptEncoder Encoder = JavaScriptEncoder.Create(UnicodeRanges.All);
    private static readonly string[] SensitiveKeys = ["", "key", "pass", "pin", "code", "sig", "auth", "bearer", "jwt"];

    private static readonly string[] SensitiveNames =
    [
        "password", "passwd", "pwd", "passphrase", "secret", "token", "authorization", "cookie",
        "credential", "apikey", "privatekey", "accesskey", "signature", "session", "csrf", "xsrf",
        "connectionstring", "securitystamp", "verificationcode", "otp", "prompt", "messages",
        "assertion", "clientkey", "refreshkey", "cardnumber", "cvv", "passcode", "securitycode",
        "returnurl", "redirecturi", "signedurl", "resetcode", "bearer", "accesscode"
    ];

    // Keep credentials, AI conversations and protocol envelopes out of both directions of a trace.
    private static readonly string[] PrivateSegments =
    [
        "auth", "authentication", "login", "logout", "oauth", "oauth2", "openid-connect", "realms",
        "token", "password", "reset-password", "signin-oidc", "signout-callback-oidc", "mcp",
        "ai-assistant", "chat", "messages", "completions", "responses", "generate", "converse",
        "signin", "signup", "register", "credentials", "keycloak", "embeddings", "converse-stream",
        "communications", "delivery-preferences", "attachments", "snapshots", "ngb-communications", "ngb-attachments",
        "hubs", "logout-callback", "signout-oidc", "local-logout"
    ];

    public static bool IsPrivatePath(string path, string? callbackPath, string? mcpPath)
    {
        var decoded = Uri.UnescapeDataString(path);
        var candidate = callbackPath == "/" ? decoded : decoded.TrimEnd('/');

        // Match the mapped route at a segment boundary, including a proxy prefix and MCP subroutes.
        if (mcpPath is not null && (decoded.EndsWith(mcpPath, StringComparison.OrdinalIgnoreCase)
            || decoded.Contains(mcpPath + "/", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return callbackPath is not null && candidate.EndsWith(callbackPath, StringComparison.OrdinalIgnoreCase)
            || decoded.Split('/').Any(segment => PrivateSegments.Contains(segment, StringComparer.OrdinalIgnoreCase));
    }

    private static bool IsSensitive(string name)
    {
        var key = new string(name.Where(char.IsAsciiLetterOrDigit).ToArray()).ToLowerInvariant();
        return SensitiveKeys.Contains(key) || SensitiveNames.Any(key.Contains);
    }

    private static bool IsCredential(string value)
        => value.Contains("Bearer ", StringComparison.OrdinalIgnoreCase)
            || value.Contains("Basic ", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("eyJ", StringComparison.Ordinal);

    public static string? Query(string query)
    {
        if (query.Length is <= 1 or > MaxQueryLength)
            return null;

        var pairs = query[1..].Split('&');
        for (var index = 0; index < pairs.Length; index++)
        {
            var pair = pairs[index];
            var separator = pair.IndexOf('=');
            if (separator <= 0)
                return null;

            var name = pair[..separator];
            var value = WebUtility.UrlDecode(pair[(separator + 1)..]);
            if (IsSensitive(WebUtility.UrlDecode(name)) || IsCredential(value))
                pairs[index] = name + "=" + Redacted;
        }

        return string.Join('&', pairs);
    }

    public static string? Json(ReadOnlyMemory<byte> utf8)
    {
        try
        {
            using var document = JsonDocument.Parse(utf8, new JsonDocumentOptions { MaxDepth = MaxJsonDepth });
            if (document.RootElement.ValueKind is not (JsonValueKind.Array or JsonValueKind.Object))
                return null;

            using var buffer = new MemoryStream();
            var options = new JsonWriterOptions { Encoder = Encoder };
            using (var writer = new Utf8JsonWriter(buffer, options))
                Write(writer, document.RootElement);

            return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            // Invalid UTF-8 and unpaired surrogates may fail only when a string is decoded.
            return null;
        }
    }

    private static void Write(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();

                foreach (var property in element.EnumerateObject())
                {
                    writer.WritePropertyName(property.Name);
                    if (IsSensitive(property.Name))
                        writer.WriteStringValue(Redacted);
                    else
                        Write(writer, property.Value);
                }

                writer.WriteEndObject();
                break;

            case JsonValueKind.Array:
                writer.WriteStartArray();

                foreach (var item in element.EnumerateArray())
                    Write(writer, item);

                writer.WriteEndArray();
                break;

            case JsonValueKind.String when IsCredential(element.GetString()!):
                writer.WriteStringValue(Redacted);
                break;

            default:
                element.WriteTo(writer);
                break;
        }
    }
}
