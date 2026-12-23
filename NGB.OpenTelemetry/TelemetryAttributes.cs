namespace NGB.OpenTelemetry;

/// <summary>Transport and resource attributes read from or sent to the OpenTelemetry SDK.</summary>
internal static class TelemetryAttributes
{
    public const string PlatformVersion = "ngb.platform.version";
    public const string DeploymentEnvironment = "deployment.environment.name";
    public const string HttpRequestMethod = "http.request.method";
    public const string HttpRoute = "http.route";
    public const string HttpResponseStatusCode = "http.response.status_code";
    public const string HttpRequestBodySize = "http.request.body.size";
    public const string HttpResponseBodySize = "http.response.body.size";
    public const string UrlScheme = "url.scheme";
    public const string UrlPath = "url.path";
    public const string UrlQuery = "url.query";
    public const string ServerAddress = "server.address";
    public const string ServerPort = "server.port";
    public const string HttpController = "ngb.http.controller";
    public const string HttpAction = "ngb.http.action";
    public const string Probe = "ngb.probe";
    public const string ErrorType = "error.type";
    public const string HttpRequestBody = "ngb.http.request.body";
    public const string NetworkProtocolVersion = "network.protocol.version";
    public const string DbSystemName = "db.system.name";
    public const string DbQueryText = "db.query.text";
    public const string DbResponseStatusCode = "db.response.status_code";
    public const string DbConnectionState = "db.client.connection.state";
    public const string SqlFingerprint = "ngb.sql.fingerprint";
    public const string GcHeapGeneration = "gc.heap.generation";
    public const string ExceptionMessage = "exception.message";
    public const string ExceptionType = "exception.type";
    public const string ExceptionStackTrace = "exception.stacktrace";
}
