using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using NGB.OpenTelemetry.Http;
using NGB.Tools.Diagnostics;
using NGB.Tools.Exceptions;
using NGB.Tools.Http;
using OpenTelemetry.Exporter;
using Keys = NGB.OpenTelemetry.ObservabilityConfigurationKeys;

namespace NGB.OpenTelemetry;

internal sealed class ObservabilityOptions
{
    // NGB startup validation limits. The header budget covers the complete encoded setting.
    private const int MaxServiceNameLength = 128;
    private const int MaxExporterHeadersLength = 8192;

    private const string HttpProtobufProtocol = "http/protobuf";
    private const string GrpcProtocol = "grpc";
    private const string TracesPath = "/v1/traces";
    private const string MetricsPath = "/v1/metrics";
    private const string LogsPath = "/v1/logs";

    private static readonly string[] CertificateSettings =
    [
        "OTEL_EXPORTER_OTLP_CERTIFICATE", "OTEL_EXPORTER_OTLP_CLIENT_CERTIFICATE", "OTEL_EXPORTER_OTLP_CLIENT_KEY"
    ];

    private bool UseSdkCertificates { get; init; }
    public required ExportMonitor.Signal TraceDelivery { get; init; }
    public required ExportMonitor.Signal MetricDelivery { get; init; }
    public required ExportMonitor.Signal LogDelivery { get; init; }
    public required bool Metrics { get; init; }
    public required bool Tracing { get; init; }
    public bool CaptureQueryString { get; init; }
    public int RequestBodyBytes { get; init; }
    public LogLevel? LogsMinimumLevel { get; init; }
    public required double Ratio { get; init; }
    public required Uri Endpoint { get; init; }
    public required OtlpExportProtocol Protocol { get; init; }
    public required string ServiceName { get; init; }
    public string? Headers { get; init; }

    public static ObservabilityOptions? Read(
        IConfiguration configuration,
        string applicationName,
        bool development = false)
    {
        if (!ReadSwitch(configuration, Keys.Enabled, false))
            return null;

        var metrics = ReadSwitch(configuration, Keys.MetricsEnabled, true);
        var tracing = ReadSwitch(configuration, Keys.TracingEnabled, true);
        var logs = ReadSwitch(configuration, Keys.LogsEnabled, false);

        if (!metrics && !tracing && !logs)
            throw Invalid(Keys.Enabled);

        var ratio = ObservabilityDefaults.SamplingRatio;
        if (tracing && configuration[Keys.SamplingRatio] is { } value
            && (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out ratio)
                || !double.IsFinite(ratio)
                || ratio is < 0 or > 1))
        {
            throw Invalid(Keys.SamplingRatio);
        }

        var protocol = ReadProtocol(configuration);
        var endpoint = ReadEndpoint(configuration, protocol);
        var name = configuration[Keys.ServiceName]
            ?? ResourceServiceName(configuration[Keys.ResourceAttributes])
            ?? applicationName;

        if (name is not { Length: > 0 and <= MaxServiceNameLength }
            || !name.All(DiagnosticValues.IsIdentifierCharacter))
        {
            throw Invalid(Keys.ServiceName);
        }

        var headers = configuration[Keys.ExporterHeaders];
        if (headers is { Length: > MaxExporterHeadersLength }
            || headers?.Any(char.IsControl) == true
            || headers is { Length: > 0 } && !ValidHeaders(headers))
        {
            throw Invalid(Keys.ExporterHeaders);
        }

        return new ObservabilityOptions
        {
            TraceDelivery = new("traces", endpoint, protocol, "/opentelemetry.proto.collector.trace.v1.TraceService/Export"),
            MetricDelivery = new("metrics", endpoint, protocol, "/opentelemetry.proto.collector.metrics.v1.MetricsService/Export"),
            LogDelivery = new("logs", endpoint, protocol, "/opentelemetry.proto.collector.logs.v1.LogsService/Export"),
            UseSdkCertificates = CertificateSettings.Any(key => !string.IsNullOrWhiteSpace(configuration[key])),
            Metrics = metrics,
            Tracing = tracing,
            CaptureQueryString = tracing && ReadSwitch(configuration, Keys.CaptureQueryString, development),
            RequestBodyBytes = tracing && ReadSwitch(configuration, Keys.CaptureRequestBody, development)
                ? ReadBodyLimit(configuration)
                : 0,
            LogsMinimumLevel = logs ? ReadLogLevel(configuration) : null,
            Ratio = ratio,
            Endpoint = endpoint,
            Protocol = protocol,
            Headers = headers,
            ServiceName = name
        };
    }

    private static int ReadBodyLimit(IConfiguration configuration)
    {
        if (configuration[Keys.MaxRequestBodyBytes] is not { } value)
            return ObservabilityDefaults.RequestBodyBytes;

        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var bytes)
            || bytes is < 1 or > ObservabilityDefaults.RequestBodyByteLimit)
        {
            throw Invalid(Keys.MaxRequestBodyBytes);
        }

        return bytes;
    }

    private static LogLevel ReadLogLevel(IConfiguration configuration)
    {
        if (configuration[Keys.LogsMinimumLevel] is not { } value)
            return LogLevel.Information;

        if (!Enum.TryParse<LogLevel>(value, true, out var level)
            || level >= LogLevel.None 
            || !Enum.GetNames<LogLevel>().Contains(value, StringComparer.OrdinalIgnoreCase))
        {
            throw Invalid(Keys.LogsMinimumLevel);
        }

        return level;
    }

    private static bool ReadSwitch(IConfiguration configuration, string key, bool fallback)
    {
        if (configuration[key] is not { } raw)
            return fallback;

        return bool.TryParse(raw, out var enabled) ? enabled : throw Invalid(key);
    }

    private static OtlpExportProtocol ReadProtocol(IConfiguration configuration)
    {
        var protocolOverride = configuration[Keys.ExporterProtocol];
        var protocol = protocolOverride ?? configuration[Keys.Protocol] ?? HttpProtobufProtocol;

        return protocol.ToLowerInvariant() switch
        {
            "httpprotobuf" or HttpProtobufProtocol => OtlpExportProtocol.HttpProtobuf,
            GrpcProtocol => OtlpExportProtocol.Grpc,
            _ => throw Invalid(protocolOverride is null ? Keys.Protocol : Keys.ExporterProtocol)
        };
    }

    private static Uri ReadEndpoint(IConfiguration configuration, OtlpExportProtocol protocol)
    {
        var endpointOverride = configuration[Keys.ExporterEndpoint];
        var port = protocol == OtlpExportProtocol.Grpc
            ? ObservabilityDefaults.OtlpGrpcPort
            : ObservabilityDefaults.OtlpHttpPort;
        var address = endpointOverride ?? configuration[Keys.Endpoint] ?? $"http://localhost:{port}";

        if (!Uri.TryCreate(address, UriKind.Absolute, out var endpoint)
            || !HttpEndpointUri.IsAbsoluteHttp(endpoint)
            || (protocol == OtlpExportProtocol.Grpc && (endpoint.AbsolutePath != "/" || endpoint.Port == ObservabilityDefaults.OtlpHttpPort))
            || (protocol == OtlpExportProtocol.HttpProtobuf && endpoint.Port == ObservabilityDefaults.OtlpGrpcPort)
            || endpoint.AbsolutePath.TrimEnd('/').EndsWith(TracesPath, StringComparison.OrdinalIgnoreCase)
            || endpoint.AbsolutePath.TrimEnd('/').EndsWith(LogsPath, StringComparison.OrdinalIgnoreCase)
            || endpoint.AbsolutePath.TrimEnd('/').EndsWith(MetricsPath, StringComparison.OrdinalIgnoreCase))
        {
            throw Invalid(endpointOverride is null ? Keys.Endpoint : Keys.ExporterEndpoint);
        }

        return endpoint;
    }

    private static bool ValidHeaders(string headers)
    {
        foreach (var pair in headers.Split(',', StringSplitOptions.TrimEntries))
        {
            var separator = pair.IndexOf('=');
            if (separator < 1 || separator == pair.Length - 1)
                return false;

            var name = pair[..separator].Trim();
            if (name.Length == 0 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
                return false;
        }

        return true;
    }

    private static string? ResourceServiceName(string? attributes)
        => attributes?
            .Split(',', StringSplitOptions.TrimEntries)
            .LastOrDefault(attribute => attribute.StartsWith(Keys.ResourceServiceNamePrefix, StringComparison.Ordinal))
            ?[Keys.ResourceServiceNamePrefix.Length..];

    private static NgbConfigurationViolationException Invalid(string key)
        => new($"Invalid configuration for '{key}'.");

    public void ConfigureTraces(OtlpExporterOptions exporter) => Configure(exporter, TraceDelivery);

    public void ConfigureMetrics(OtlpExporterOptions exporter) => Configure(exporter, MetricDelivery);

    public void ConfigureLogs(OtlpExporterOptions exporter) => Configure(exporter, LogDelivery);

    private void Configure(OtlpExporterOptions exporter, ExportMonitor.Signal signal)
    {
        exporter.Protocol = Protocol;
        exporter.Endpoint = Protocol == OtlpExportProtocol.Grpc ? Endpoint : new Uri(signal.Endpoint);
        exporter.TimeoutMilliseconds = (int)ObservabilityDefaults.ExportTimeout.TotalMilliseconds;
        exporter.Headers = Headers;

        // Preserve SDK CA and client certificate handling when explicitly configured.
        var certificateClient = UseSdkCertificates ? exporter.HttpClientFactory : null;
        exporter.HttpClientFactory = () => ExportTransport.CreateClient(signal, Protocol, exporter.MaxResponseSizeBytes, certificateClient);
    }
}
