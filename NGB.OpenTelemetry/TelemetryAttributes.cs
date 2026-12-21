namespace NGB.OpenTelemetry;

/// <summary>Transport and resource attributes read from or sent to the OpenTelemetry SDK.</summary>
internal static class TelemetryAttributes
{
    public const string PlatformVersion = "ngb.platform.version";
    public const string DeploymentEnvironment = "deployment.environment.name";
    public const string HttpRequestMethod = "http.request.method";
    public const string HttpRoute = "http.route";
    public const string HttpResponseStatusCode = "http.response.status_code";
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
