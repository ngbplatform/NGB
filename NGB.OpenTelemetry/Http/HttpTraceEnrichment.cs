using System.Diagnostics;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NGB.Tools.Diagnostics;
using OpenTelemetry.Instrumentation.AspNetCore;
using OpenTelemetry.Instrumentation.Http;

namespace NGB.OpenTelemetry.Http;

internal sealed class HttpTraceEnrichment(ObservabilityOptions options, DiagnosticMcpPath? mcp = null)
{
    public void ConfigureServer(AspNetCoreTraceInstrumentationOptions server)
    {
        // DiagnosticListener is process-wide. Never capture bodies for another host in this process.
        server.Filter = context => context.RequestServices.GetService<HttpTraceEnrichment>() == this;
        server.EnrichWithHttpRequest = ServerRequest;
        server.EnrichWithHttpResponse = ServerResponse;
    }

    public void ConfigureClient(HttpClientTraceInstrumentationOptions client)
    {
        client.EnrichWithHttpRequestMessage = ClientRequest;
        client.EnrichWithHttpResponseMessage = ClientResponse;
        client.EnrichWithException = ClientException;
    }

    public void ServerRequest(Activity activity, HttpRequest request)
    {
        var path = request.PathBase.Add(request.Path).ToUriComponent();
        var callback = request.HttpContext.RequestServices?.GetService<DiagnosticCallbackPath>();
        var details = Start(
            activity,
            request.Scheme,
            request.Host.Host,
            request.Host.Port,
            path,
            request.QueryString.ToUriComponent(),
            request.ContentLength,
            DiagnosticHealthProbe.Matches(request.Path.Value),
            callback?.Path);

        if (details.AllowBody && request.HasJsonContentType() && !request.Headers.ContainsKey("Content-Encoding"))
            request.Body = new ObservingStream(request.Body, details.BeginCapture(options.RequestBodyBytes));
    }

    public static void ServerResponse(Activity activity, HttpResponse response)
    {
        var endpoint = response.HttpContext.GetEndpoint();
        if ((endpoint as RouteEndpoint)?.RoutePattern.RawText is { } template)
            activity.SetTag(TelemetryAttributes.HttpRoute, DiagnosticValues.RouteTemplate(template));

        if (HttpSpanDetails.From(activity) is { } details)
        {
            details.ResponseSize = response.ContentLength;
            var action = endpoint?.Metadata.GetMetadata<ControllerActionDescriptor>();
            details.Controller = action?.ControllerName;
            details.Action = action?.ActionName;
        }
    }

    public void ClientRequest(Activity activity, HttpRequestMessage request)
    {
        var uri = request.RequestUri!;
        var content = request.Content;
        var details = Start(activity, uri.Scheme, uri.Host, uri.Port, uri.AbsolutePath, uri.Query,
            content?.Headers.ContentLength, DiagnosticHealthProbe.Matches(request));

        if (details.AllowBody && content is (ByteArrayContent or JsonContent)
            && content.Headers.ContentEncoding.Count == 0
            && content.Headers.ContentType?.MediaType is { } mediaType
            && (mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
                || mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase)))
        {
            request.Content = new ObservedJsonContent(content, details.BeginCapture(options.RequestBodyBytes));
        }
    }

    public static void ClientResponse(Activity activity, HttpResponseMessage response)
    {
        if (HttpSpanDetails.From(activity) is { } details)
            details.ResponseSize = response.Content.Headers.ContentLength;
    }

    internal static void ClientException(Activity activity, Exception error)
    {
        // A cancelled request alone is insufficient evidence of a connection timeout.
        if (error is HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError, InnerException: TimeoutException })
            activity.SetTag(TelemetryAttributes.ErrorType, "connection_timeout");
        else if (error is TimeoutException or OperationCanceledException { InnerException: TimeoutException })
            activity.SetTag(TelemetryAttributes.ErrorType, "timeout");
    }

    private HttpSpanDetails Start(
        Activity activity,
        string scheme,
        string host,
        int? port,
        string path,
        string query,
        long? contentLength,
        bool probe,
        string? callbackPath = null)
    {
        var details = new HttpSpanDetails
        {
            Scheme = scheme,
            Address = host,
            Port = port ?? (scheme == Uri.UriSchemeHttps ? 443 : 80),
            RequestSize = contentLength
        };

        if (probe)
            HealthProbe.Start(activity);

        if (!HttpPayload.IsPrivatePath(path, callbackPath, mcp?.Path))
        {
            details.Path = path;
            if (!probe && options.CaptureQueryString)
                details.Query = HttpPayload.Query(query);

            details.AllowBody = !probe
                && options.RequestBodyBytes > 0
                && (contentLength is null || contentLength > 0 && contentLength <= options.RequestBodyBytes);
        }

        activity.SetCustomProperty(HttpSpanDetails.Property, details);
        return details;
    }
}
