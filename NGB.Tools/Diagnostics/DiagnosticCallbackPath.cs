namespace NGB.Tools.Diagnostics;

/// <summary>The admin console can move its OIDC callback away from the default path.</summary>
internal sealed class DiagnosticCallbackPath(string path)
{
    public string Path { get; } = path;
}
