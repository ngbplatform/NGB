using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NGB.Hosting.AspNetCore.Logging;
using NGB.Tools.Diagnostics;
using Serilog;

namespace NGB.Hosting.AspNetCore;

public static class DependencyInjection
{
    private const string CompletelyAllowedCorsPolicyName = "CompletelyAllowedCorsPolicy";

    public static void AddSerilog(this ConfigureHostBuilder host)
    {
        ArgumentNullException.ThrowIfNull(host);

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
