using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NGB.Hosting.AspNetCore.Logging;
using NGB.Tools.Diagnostics;
using Serilog;
using Serilog.AspNetCore;
using Serilog.Events;

namespace NGB.Hosting.AspNetCore;

public static class DependencyInjection
{
    private const string CompletelyAllowedCorsPolicyName = "CompletelyAllowedCorsPolicy";

    public static void AddSerilog(this ConfigureHostBuilder host)
    {
        ArgumentNullException.ThrowIfNull(host);

        host.ConfigureServices((_, services) => services.Configure<RequestLoggingOptions>(options =>
        {
            var defaultLevel = options.GetLevel;
            options.GetLevel = (context, elapsed, error) =>
            {
                if (!DiagnosticHealthProbe.Matches(context.Request.Path.Value))
                    return defaultLevel(context, elapsed, error);

                if (error is not null || context.Response.StatusCode is < 200 or >= 300)
                    return LogEventLevel.Error;

                return elapsed >= DiagnosticHealthProbe.SlowCheck.TotalMilliseconds
                    ? LogEventLevel.Warning
                    : LogEventLevel.Debug;
            };

            options.EnrichDiagnosticContext = (diagnostics, context) =>
            {
                if ((context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText is { } route)
                    diagnostics.Set(DiagnosticLogProperties.RequestRoute, DiagnosticValues.RouteTemplate(route));
            };
        }));

        host.UseSerilog((context, services, configuration) =>
        {
            var settings = context.Configuration.GetSection("Serilog").AsEnumerable()
                .Where(entry => entry.Value is not null)
                .ToArray();

            static bool IsSink(string key) => key.StartsWith("Serilog:WriteTo:", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("Serilog:AuditTo:", StringComparison.OrdinalIgnoreCase);

            // Enrich only on the input side. Applying FromLogContext again after
            // projection could reintroduce arbitrary scoped state into Console or Seq.
            var source = new ConfigurationBuilder()
                .AddInMemoryCollection(settings.Where(entry => !IsSink(entry.Key)))
                .Build();
            var sinks = new ConfigurationBuilder()
                .AddInMemoryCollection(settings.Where(entry => IsSink(entry.Key)
                    || entry.Key.StartsWith("Serilog:Using:", StringComparison.OrdinalIgnoreCase)))
                .Build();

            var output = new LoggerConfiguration()
                .MinimumLevel.Verbose()
                .ReadFrom.Configuration(sinks)
                .CreateLogger();
            var logs = services.GetKeyedService<ILoggerFactory>(typeof(DiagnosticLogRecord))
                ?.CreateLogger(DiagnosticSources.Operations);
            var sink = new DiagnosticSink(output, context.HostingEnvironment.ApplicationName, logs);
            configuration.ReadFrom.Configuration(source).WriteTo.Sink(sink);
        });
    }

    public static IServiceCollection AddCompletelyAllowedCorsPolicy(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddCors(options => options.AddPolicy(CompletelyAllowedCorsPolicyName, policy =>
        {
            policy.AllowAnyOrigin()
                .AllowAnyMethod()
                .AllowAnyHeader();
        }));

        return services;
    }

    public static IApplicationBuilder UseCompletelyAllowedCorsPolicy(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        return app.UseCors(CompletelyAllowedCorsPolicyName);
    }

    public static IServiceCollection AddHealthCheckHttpClient(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services
            .AddHttpClient("HealthCheckHttpClient")
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
#if DEBUG
                ServerCertificateCustomValidationCallback = (_, _, _, _) => true
#endif
            });

        return services;
    }
}
