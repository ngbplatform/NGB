using System.Globalization;
using Microsoft.Extensions.Configuration;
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

    public required bool Metrics { get; init; }
    public required bool Tracing { get; init; }
    public required double Ratio { get; init; }
    public required Uri Endpoint { get; init; }
    public required OtlpExportProtocol Protocol { get; init; }
    public required string ServiceName { get; init; }
    public string? Headers { get; init; }

    public static ObservabilityOptions? Read(IConfiguration configuration, string applicationName)
    {
        if (!ReadSwitch(configuration, Keys.Enabled, false))
            return null;

        var metrics = ReadSwitch(configuration, Keys.MetricsEnabled, true);
        var tracing = ReadSwitch(configuration, Keys.TracingEnabled, true);
        if (!metrics && !tracing)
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
            Metrics = metrics,
            Tracing = tracing,
            Ratio = ratio,
            Endpoint = endpoint,
            Protocol = protocol,
            Headers = headers,
            ServiceName = name
        };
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

    public void ConfigureTraces(OtlpExporterOptions exporter) => Configure(exporter, TracesPath);

    public void ConfigureMetrics(OtlpExporterOptions exporter) => Configure(exporter, MetricsPath);

    private void Configure(OtlpExporterOptions exporter, string signalPath)
    {
        exporter.Protocol = Protocol;
        exporter.Endpoint = Protocol == OtlpExportProtocol.Grpc
            ? Endpoint
            : new Uri($"{Endpoint.AbsoluteUri.TrimEnd('/')}{signalPath}");
        exporter.Headers = Headers;
        exporter.TimeoutMilliseconds = (int)ObservabilityDefaults.ExportTimeout.TotalMilliseconds;
    }
}
