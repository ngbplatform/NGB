namespace NGB.Tools.Diagnostics;

/// <summary>Stable names used both when creating and when subscribing to sources and meters.</summary>
internal static class DiagnosticSources
{
    public const string ServiceNamespace = "NGB";
    public const string Prefix = ServiceNamespace + ".";
    public const string Operations = Prefix + "Operations";
    public const string Application = Prefix + "Application";
    public const string DocumentActionsWorkCenter = Prefix + "Platform.DocumentActionsWorkCenter";
    public const string Platform = Prefix + "Platform";
    public const string Reporting = Prefix + "Reporting";
    public const string Communications = Prefix + "Communications";
    public const string BackgroundJobs = Prefix + "BackgroundJobs";
    public const string Mcp = Prefix + "Mcp";
    public const string AiAssistant = Prefix + "AiAssistant";
    public const string AiAssistantModel = Prefix + "AiAssistant.Model";
}
