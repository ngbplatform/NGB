namespace NGB.Tools.Diagnostics;

internal static class DiagnosticHealthProbe
{
    public static readonly TimeSpan SlowCheck = TimeSpan.FromSeconds(1);
    public static readonly HttpRequestOptionsKey<bool> RequestKey = new("NGB.HealthProbe");

    public static bool Matches(string? path)
        => path.AsSpan().TrimEnd('/').Equals("/health", StringComparison.OrdinalIgnoreCase);

    public static bool Matches(HttpRequestMessage request)
        => request.Options.TryGetValue(RequestKey, out var probe)
           && probe || Matches(request.RequestUri!.AbsolutePath);
}
