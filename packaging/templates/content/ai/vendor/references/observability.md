# Observability and diagnostics

Target NGB 3.7.0. Consult the [host registration](contracts/NGB.Platform.OpenTelemetry.json)
and [application operations](contracts/NGB.Platform.Tools.json) contracts.

The API, jobs process and watchdog each register AddNgbOpenTelemetry once.
The starter ships with export disabled. Set OBSERVABILITY_ENABLED=true in the
private Compose environment only after choosing an appropriate receiver. Existing
3.6.0 deployments keep their own telemetry configuration. Review the proposed
files and private environment before enabling export. Never commit OTLP headers.
Use the local Grafana administrator generated in the private environment.
For a copy of projected Serilog events in Loki, opt in with both
`OBSERVABILITY_ENABLED=true` and `OBSERVABILITY_LOGS_ENABLED=true`.
Keep Seq enabled and avoid registering a second, unfiltered logger provider.

Use one NgbDiagnostics instance per module, owned by the host. Register fixed
operation and stage codes at startup. Use ExecuteAsync for a callback or dispose
a StartOperation scope and mark the outcome. Count completed work once. Retain
the existing transaction, permissions, feature flags and audit behavior. A
successful stage does not establish that the enclosing transaction committed.

For Equipment Inspection, register inspection.schedule and inspection.plan,
then wrap the existing scheduling callback with the following call.

```csharp
await diagnostics.ExecuteAsync("inspection.schedule", async (operation, token) =>
{
    using var stage = operation.StartStage("inspection.plan");
    await planAsync(token);
}, ct);
```

Use the application prefix for custom counters. Never derive a series name or
label from input. Avoid payloads, secrets, exception messages, prompts, URLs,
queries and identifiers in metric labels. Investigate a trace in Tempo and
search Seq by the exact trace ID. A span can have no matching log events.
When Loki export is enabled, follow Related logs in Tempo. Logs and audit remain separate.

## Communications

Check Communications Delivery, provider state, blocked work and Unknown outcomes on the NGB Communications dashboard.
See [outbound communications](communications.md).
