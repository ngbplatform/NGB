# NGB.Platform.OpenTelemetry

Optional OTLP traces and metrics for NGB hosts. Install this package in the API, Background Jobs or Watchdog executable.

```csharp
using NGB.OpenTelemetry;

builder.Services.AddNgbOpenTelemetry(builder.Configuration, builder.Environment);
```

Export is disabled until `Observability__Enabled=true`. For development, point
`Observability__Otlp__Endpoint` at an isolated HTTP/protobuf receiver. Use HTTPS and a
secret store for production. Serilog and audit logging remain independent.

Applications with their own OpenTelemetry providers can call `AddNgbSources()` and
`AddNgbMeters()` on the respective builders. The application retains ownership of
the sampler, data protection, exporter and resource configuration.
