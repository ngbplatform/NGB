using System.Net.Http.Metrics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Http;
using NGB.Tools.Diagnostics;

namespace NGB.OpenTelemetry.Http;

/// <summary>Mark duration measurements independently of trace sampling, including metrics-only hosts.</summary>
internal sealed class ProbeMetrics : IStartupFilter, IHttpMessageHandlerBuilderFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        => app =>
        {
            app.Use((context, proceed) =>
            {
                if (DiagnosticHealthProbe.Matches(context.Request.Path.Value))
                {
                    context.Features.Get<IHttpMetricsTagsFeature>()?.Tags.Add(
                        new KeyValuePair<string, object?>(TelemetryAttributes.Probe, true));
                }

                return proceed(context);
            });

            next(app);
        };

    public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next)
        => builder =>
        {
            next(builder);
            builder.AdditionalHandlers.Add(new ProbeHandler());
        };

    private sealed class ProbeHandler : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Mark(request);
            return base.SendAsync(request, cancellationToken);
        }

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Mark(request);
            return base.Send(request, cancellationToken);
        }

        private static void Mark(HttpRequestMessage request)
        {
            if (DiagnosticHealthProbe.Matches(request))
            {
                HttpMetricsEnrichmentContext.AddCallback(
                    request,
                    static context => context.AddCustomTag(TelemetryAttributes.Probe, true));
            }
        }
    }
}
