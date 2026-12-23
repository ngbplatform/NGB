namespace NGB.OpenTelemetry;

internal static class ObservabilityConfigurationKeys
{
    private const string Section = "Observability:";
    public const string Enabled = Section + "Enabled";
    public const string MetricsEnabled = Section + "Metrics:Enabled";
    public const string LogsEnabled = Section + "Logs:Enabled";
    public const string LogsMinimumLevel = Section + "Logs:MinimumLevel";
    public const string TracingEnabled = Section + "Tracing:Enabled";
    public const string SamplingRatio = Section + "Tracing:SamplingRatio";
    public const string CaptureQueryString = Section + "Http:CaptureQueryString";
    public const string CaptureRequestBody = Section + "Http:CaptureRequestBody";
    public const string MaxRequestBodyBytes = Section + "Http:MaxRequestBodyBytes";
    public const string Protocol = Section + "Otlp:Protocol";
    public const string Endpoint = Section + "Otlp:Endpoint";

    public const string ExporterEndpoint = "OTEL_EXPORTER_OTLP_ENDPOINT";
    public const string ExporterProtocol = "OTEL_EXPORTER_OTLP_PROTOCOL";
    public const string ExporterHeaders = "OTEL_EXPORTER_OTLP_HEADERS";
    public const string ServiceName = "OTEL_SERVICE_NAME";
    public const string ResourceAttributes = "OTEL_RESOURCE_ATTRIBUTES";
    public const string ResourceServiceNamePrefix = "service.name=";
}
