namespace NGB.OpenTelemetry;

internal static class TelemetrySources
{
    public const string Npgsql = "Npgsql";
    public const string HttpClient = "System.Net.Http";
    public const string AspNetCore = "Microsoft.AspNetCore";
    public const string AspNetCoreHosting = "Microsoft.AspNetCore.Hosting";
    public const string Runtime = "System.Runtime";

    public static bool IsTransport(string name) => name is Npgsql or HttpClient or AspNetCore;
}
