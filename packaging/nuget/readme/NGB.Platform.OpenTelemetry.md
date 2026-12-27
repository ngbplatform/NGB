# NGB.Platform.OpenTelemetry

Optional OTLP traces, metrics and structured logs for NGB hosts. Install this package in the API, Background Jobs or Watchdog executable.

```csharp
using NGB.OpenTelemetry;

builder.Services.AddNgbOpenTelemetry(builder.Configuration, builder.Environment);
```

Export is disabled until `Observability__Enabled=true`. For development, point
`Observability__Otlp__Endpoint` at an isolated HTTP/protobuf receiver. Use HTTPS and a
secret store for production.

The package uses the ASP.NET Core shared framework. Sampled ASP.NET Core and
HttpClient spans include the method, destination, path and response status.
Incoming requests also carry the matched route and MVC action when available.
Use the NGB Serilog host and `app.UseSerilogRequestLogging()` to include the
route template in Seq and Loki.
Client failures include a bounded `error.type` without exception messages.
Routine successful `/health` probes and external checks made by
`BaseHttpExternalHealthCheck` under one second are filtered from traces.
Failed and slow probes remain eligible for export after sampling. Serilog logs
fast successful `/health` requests at Debug, slow successes at Warning and
exceptions or non-2xx responses at Error.

`Observability__Http__CaptureQueryString` and `Observability__Http__CaptureRequestBody`
default to true only in Development. The request body limit is 8192 UTF-8
bytes. Set `Observability__Http__MaxRequestBodyBytes` between 1 and 65536.
Known credential fields are masked. Keep both switches off with real data
unless the payloads have been reviewed. Response bodies are never captured.
The built-in SignalR hub paths, configured admin OIDC callback and routes
registered through `MapNgbMcp` omit concrete paths, queries and request bodies
even when capture is enabled.

Traced Npgsql commands expose the complete SQL text in `db.query.text`, including
comments and inline literals. Bind sensitive values as parameters and restrict
access to trace storage. The NGB exporter excludes bound parameter values.

With the NGB Serilog host, set `Observability__Logs__Enabled=true` to send a
second copy of projected events to the OTLP collector. The additional
`Observability__Logs__MinimumLevel` filter defaults to `Information`. Console,
Seq and audit continue to work when the receiver is unavailable.

With metrics enabled, inspect `ngb.otlp.export.failures`, `ngb.otlp.queue.dropped`,
`ngb.otlp.serialization.dropped`, `ngb.otlp.size.dropped` and `ngb.otlp.rejected`
by signal. A partial acceptance can advance `ngb.otlp.last_success`. The host
reports failures and losses to standard error at most once a minute per signal.

Applications with their own OpenTelemetry providers can call `AddNgbSources()` and
`AddNgbMeters()` on the respective builders. The application retains ownership of
the sampler, data protection, exporter and resource configuration.
