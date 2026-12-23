# NGB.Platform.OpenTelemetry

Optional OTLP traces, metrics and structured logs for NGB hosts. Install this package in the API, Background Jobs or Watchdog executable.

```csharp
using NGB.OpenTelemetry;

builder.Services.AddNgbOpenTelemetry(builder.Configuration, builder.Environment);
```

Export is disabled until `Observability__Enabled=true`. For development, point
`Observability__Otlp__Endpoint` at an isolated HTTP/protobuf receiver. Use HTTPS and a
secret store for production.

Traced Npgsql commands expose the complete SQL text in `db.query.text`, including
comments and inline literals. Bind sensitive values as parameters and restrict
access to trace storage. The NGB exporter excludes bound parameter values.

With the NGB Serilog host, set `Observability__Logs__Enabled=true` to send a
second copy of projected events to the OTLP collector. The additional
`Observability__Logs__MinimumLevel` filter defaults to `Information`. Console,
Seq and audit continue to work when the receiver is unavailable.

Applications with their own OpenTelemetry providers can call `AddNgbSources()` and
`AddNgbMeters()` on the respective builders. The application retains ownership of
the sampler, data protection, exporter and resource configuration.
