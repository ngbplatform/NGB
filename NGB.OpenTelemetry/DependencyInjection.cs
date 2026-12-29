using System.Diagnostics.Metrics;
using System.Reflection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using NGB.OpenTelemetry.Http;
using NGB.Tools.Diagnostics;
using OpenTelemetry.Exporter;
using OpenTelemetry.Instrumentation.AspNetCore;
using OpenTelemetry.Instrumentation.Http;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace NGB.OpenTelemetry;

public static class DependencyInjection
{
    private sealed class Registration;

    /// <summary>Configures the optional NGB-owned pipeline once per application.</summary>
    public static IServiceCollection AddNgbOpenTelemetry(this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        if (services.Any(descriptor => descriptor.ServiceType == typeof(Registration)))
            return services;

        var options = ObservabilityOptions.Read(configuration, environment.ApplicationName, environment.IsDevelopment());
        if (options is null)
            return services;

        var version = ApplicationVersion(Assembly.GetEntryAssembly());
        var instance = Guid.NewGuid().ToString("D");

        ResourceBuilder Resource() => ResourceBuilder.CreateEmpty()
            .AddService(options.ServiceName, DiagnosticSources.ServiceNamespace, version, serviceInstanceId: instance)
            .AddAttributes(new Dictionary<string, object>
            {
                [TelemetryAttributes.PlatformVersion] = NgbTrace.Version,
                [TelemetryAttributes.DeploymentEnvironment] = environment.EnvironmentName
            });

        void ConfigureMetrics(OtlpExporterOptions exporter, MetricReaderOptions reader)
        {
            options.ConfigureMetrics(exporter);
            reader.PeriodicExportingMetricReaderOptions.ExportIntervalMilliseconds =
                (int)ObservabilityDefaults.MetricsExportInterval.TotalMilliseconds;
        }

        services.AddSingleton(new Registration());
        services.AddSingleton<IHostedService>(_ => new ExportMonitor(options));
        if (options.LogsMinimumLevel is { } minimumLevel)
        {
            // A separate factory never receives unprojected host logs, exceptions or scopes.
            services.AddKeyedSingleton<ILoggerFactory>(
                typeof(DiagnosticLogRecord),
                (_, _) => new DiagnosticLogExport(options, minimumLevel, Resource()).CreateFactory());
        }

        var builder = services.AddOpenTelemetry();

        if (options.Tracing)
        {
            services.AddSingleton(provider => new HttpTraceEnrichment(options, provider.GetService<DiagnosticMcpPath>()));
            services.AddOptions<AspNetCoreTraceInstrumentationOptions>()
                .Configure<HttpTraceEnrichment>((server, http) => http.ConfigureServer(server));
            services.AddOptions<HttpClientTraceInstrumentationOptions>()
                .Configure<HttpTraceEnrichment>((client, http) => http.ConfigureClient(client));
            builder.WithTracing(tracing => tracing
                .SetResourceBuilder(Resource())
                .SetSampler(new NgbSampler(options.Ratio))
                .AddNgbSources()
                .AddSource(TelemetrySources.Npgsql)
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddProcessor(new ExportPolicy())
                .AddOtlpExporter(options.ConfigureTraces));
        }

        if (options.Metrics)
        {
            services.AddSingleton(NgbMetricsEnabled.Instance);
            services.AddSingleton<IStartupFilter, ProbeMetrics>();
            services.AddSingleton<IHttpMessageHandlerBuilderFilter, ProbeMetrics>();
            builder.WithMetrics(metrics => metrics
                .SetResourceBuilder(Resource())
                .AddNgbMeters()
                // Views remove high-cardinality tags, but the SDK can retain them
                // on exemplars. Never export a pool name or HTTP peer this way.
                .SetExemplarFilter(ExemplarFilterType.AlwaysOff)
                .AddMeter(
                    ExportMonitor.MeterName,
                    TelemetrySources.Runtime,
                    TelemetrySources.AspNetCoreHosting,
                    TelemetrySources.HttpClient,
                    TelemetrySources.Npgsql)
                .AddView(View)
                .AddOtlpExporter(ConfigureMetrics));
        }

        return services;
    }

    /// <summary>Subscribe from an application-owned provider without changing its export policy.</summary>
    public static TracerProviderBuilder AddNgbSources(this TracerProviderBuilder tracing)
        => tracing.AddSource(DiagnosticSources.Communications, NgbTrace.SourceName, DiagnosticSources.DocumentActionsWorkCenter);

    public static MeterProviderBuilder AddNgbMeters(this MeterProviderBuilder metrics)
        => metrics.AddMeter(
            DiagnosticSources.Communications,
            DiagnosticSources.Platform,
            DiagnosticSources.Reporting,
            DiagnosticSources.Mcp,
            DiagnosticSources.AiAssistant,
            DiagnosticSources.AiAssistantModel,
            DiagnosticSources.BackgroundJobs,
            NgbDiagnostics.MeterName,
            NgbTrace.SourceName);

    internal static string? ApplicationVersion(Assembly? entryAssembly)
        => entryAssembly?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion.Split('+')[0];

    private static MetricStreamConfiguration? View(Instrument instrument)
    {
        if (instrument.Meter.Name is TelemetrySources.Npgsql
            or TelemetrySources.AspNetCoreHosting
            or TelemetrySources.HttpClient
            or TelemetrySources.Runtime)
        {
            return new MetricStreamConfiguration
            {
                TagKeys =
                [
                    TelemetryAttributes.DbConnectionState,
                    TelemetryAttributes.HttpRequestMethod,
                    TelemetryAttributes.HttpResponseStatusCode,
                    TelemetryAttributes.HttpRoute,
                    TelemetryAttributes.Probe,
                    TelemetryAttributes.GcHeapGeneration
                ],
                CardinalityLimit = ObservabilityDefaults.RuntimeMetricCardinalityLimit
            };
        }

        if (instrument.Meter.Name.StartsWith(DiagnosticSources.Prefix, StringComparison.Ordinal)
            && instrument is Histogram<double>
            && instrument.Unit == DiagnosticInstruments.Seconds)
        {
            return new ExplicitBucketHistogramConfiguration
            {
                Boundaries = ObservabilityDefaults.DurationBoundaries
            };
        }

        return null;
    }
}
