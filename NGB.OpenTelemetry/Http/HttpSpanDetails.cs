using System.Diagnostics;

namespace NGB.OpenTelemetry.Http;

/// <summary>Keep captured fields separate from arbitrary tags until the export allowlist has run.</summary>
internal sealed class HttpSpanDetails
{
    public const string Property = "NGB.HttpSpanDetails";

    private RequestBodyCapture? _capture;

    public required string Scheme { get; init; }
    public required string Address { get; init; }
    public required int Port { get; init; }
    public long? RequestSize { get; init; }
    public long? ResponseSize { get; set; }
    public string? Path { get; set; }
    public string? Query { get; set; }
    public string? Controller { get; set; }
    public string? Action { get; set; }
    public bool AllowBody { get; set; }

    public static HttpSpanDetails? From(Activity activity) => activity.GetCustomProperty(Property) as HttpSpanDetails;

    public RequestBodyCapture BeginCapture(int limit) => _capture = new RequestBodyCapture(limit, RequestSize);

    public void Export(Activity activity)
    {
        activity.SetCustomProperty(Property, null);
        activity.SetTag(TelemetryAttributes.UrlScheme, Scheme);
        activity.SetTag(TelemetryAttributes.ServerAddress, Address);
        activity.SetTag(TelemetryAttributes.ServerPort, Port);
        activity.SetTag(TelemetryAttributes.UrlPath, Path);
        activity.SetTag(TelemetryAttributes.UrlQuery, Query);
        activity.SetTag(TelemetryAttributes.HttpController, Controller);
        activity.SetTag(TelemetryAttributes.HttpAction, Action);
        activity.SetTag(TelemetryAttributes.HttpRequestBodySize, RequestSize ?? _capture?.Length);
        activity.SetTag(TelemetryAttributes.HttpResponseBodySize, ResponseSize);
        activity.SetTag(TelemetryAttributes.HttpRequestBody, _capture?.ReadJson());
    }
}
