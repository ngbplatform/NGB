namespace NGB.Tools.Diagnostics;

/// <summary>Shared value restrictions for structured logs and exported traces.</summary>
internal static class DiagnosticValues
{
    private const int MaxHttpRouteLength = 256;

    public const string UnknownCode = "unknown";
    public const string ExceptionSuffix = "Exception";
    public const string PostgreSql = "postgresql";

    public static bool IsIdentifierCharacter(char value)
        => char.IsAsciiLetterOrDigit(value) || value is '.' or '_' or '-';

    public static bool IsHttpMethod(object? value)
        => value is "GET" or "POST" or "PUT" or "DELETE" or "PATCH" or "OPTIONS" or "HEAD";

    public static string RouteTemplate(string route)
        => route.StartsWith('/') ? route : "/" + route;

    public static bool IsHttpRoute(object? value)
        => value is string { Length: > 0 and <= MaxHttpRouteLength } route
            && !route.Contains('=')
            && !route.Contains('@')
            && !route.Any(char.IsControl);
}
