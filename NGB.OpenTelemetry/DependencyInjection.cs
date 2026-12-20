using System.Diagnostics.Metrics;
using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using NGB.Tools.Diagnostics;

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

        var options = ObservabilityOptions.Read(configuration, environment.ApplicationName);
        if (options is null)
            return services;

        var version = ApplicationVersion(Assembly.GetEntryAssembly());
        var instance = Guid.NewGuid().ToString("D");

        ResourceBuilder Resource() => ResourceBuilder.CreateEmpty()
            .AddService(options.ServiceName, "NGB", version, serviceInstanceId: instance)
            .AddAttributes(new Dictionary<string, object>
            {
                ["ngb.platform.version"] = NgbTrace.Version,
                ["deployment.environment.name"] = environment.EnvironmentName
            });

        void ConfigureTraces(OtlpExporterOptions exporter) => options.Configure(exporter, "traces");

        void ConfigureMetrics(OtlpExporterOptions exporter, MetricReaderOptions reader)
        {
            options.Configure(exporter, "metrics");
            reader.PeriodicExportingMetricReaderOptions.ExportIntervalMilliseconds = 15000;
        }

        services.AddSingleton(new Registration());
        var builder = services.AddOpenTelemetry();

        if (options.Tracing)
        {
            builder.WithTracing(tracing => tracing
                .SetResourceBuilder(Resource())
                .SetSampler(new NgbSampler(options.Ratio))
                .AddNgbSources()
                .AddSource("Microsoft.AspNetCore", "System.Net.Http", "Npgsql")
                .AddProcessor(new ExportPolicy())
                .AddOtlpExporter(ConfigureTraces));
        }

        if (options.Metrics)
        {
            services.AddSingleton(NgbMetricsEnabled.Instance);
            builder.WithMetrics(metrics => metrics
                .SetResourceBuilder(Resource())
                .AddNgbMeters()
                // Views remove high-cardinality tags, but the SDK can retain them
                // on exemplars. Never export a pool name or HTTP peer this way.
                .SetExemplarFilter(ExemplarFilterType.AlwaysOff)
                .AddMeter("System.Runtime", "Microsoft.AspNetCore.Hosting", "System.Net.Http", "Npgsql")
                .AddView(View)
                .AddOtlpExporter(ConfigureMetrics));
        }

        return services;
    }

    /// <summary>Subscribe from an application-owned provider without changing its export policy.</summary>
    public static TracerProviderBuilder AddNgbSources(this TracerProviderBuilder tracing)
        => tracing.AddSource(NgbTrace.SourceName, "NGB.Platform.DocumentActionsWorkCenter");

    public static MeterProviderBuilder AddNgbMeters(this MeterProviderBuilder metrics)
        => metrics.AddMeter(
            "NGB.Platform",
            "NGB.Reporting",
            "NGB.Mcp",
            "NGB.AiAssistant",
            "NGB.AiAssistant.Model",
            "NGB.BackgroundJobs",
            NgbDiagnostics.MeterName,
            NgbTrace.SourceName);

    internal static string? ApplicationVersion(Assembly? entryAssembly)
        => entryAssembly?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion.Split('+')[0];

    private static MetricStreamConfiguration? View(Instrument instrument)
    {
        if (instrument.Meter.Name is "Npgsql" or "Microsoft.AspNetCore.Hosting" or "System.Net.Http" or "System.Runtime")
        {
            return new MetricStreamConfiguration
            {
                TagKeys = ["db.client.connection.state", "http.request.method", "http.response.status_code", "http.route", "gc.heap.generation"],
                CardinalityLimit = 512
            };
        }

        if (instrument.Meter.Name.StartsWith("NGB.", StringComparison.Ordinal)
            && instrument is Histogram<double>
            && instrument.Unit == "s")
        {
            return new ExplicitBucketHistogramConfiguration
            {
                Boundaries = [0.0005, 0.001, 0.0025, 0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10, 30, 60, 120, 300]
            };
        }

        return null;
    }
}
