using System.Diagnostics;
using NGB.Tools.Diagnostics;
using OpenTelemetry.Trace;

namespace NGB.OpenTelemetry;

internal sealed class NgbSampler(double ratio) : Sampler
{
    private readonly TraceIdRatioBasedSampler _root = new(ratio);

    public override SamplingResult ShouldSample(in SamplingParameters parameters)
    {
        if (NgbTrace.IsPolling)
            return new SamplingResult(SamplingDecision.Drop);

        var parent = parameters.ParentContext;
        if (parent.TraceId != default)
        {
            if (parent.IsRemote && parameters.Kind == ActivityKind.Server)
                return _root.ShouldSample(parameters);

            return Inherit(parent);
        }

        if (parameters.Kind == ActivityKind.Consumer
            && parameters.Name is DiagnosticOperations.WorkCenterOutboxProject or DiagnosticOperations.JobExecute
            && parameters.Links is ActivityLink[] { Length: 1 } links)
        {
            return Inherit(links[0].Context);
        }

        return _root.ShouldSample(parameters);
    }

    private static SamplingResult Inherit(ActivityContext parent)
        => new((parent.TraceFlags & ActivityTraceFlags.Recorded) != 0
            ? SamplingDecision.RecordAndSample
            : SamplingDecision.Drop);

    protected override bool OnShutdown(int timeoutMilliseconds) => _root.Shutdown(timeoutMilliseconds);
}
