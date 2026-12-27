namespace NGB.Tools.Diagnostics;

/// <summary>Shared by the host's MCP and HTTP instrumentation, independent of registration order.</summary>
internal sealed class DiagnosticMcpPath
{
    public string? Path { get; set; }
}
