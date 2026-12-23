using System.Diagnostics;
using NGB.Tools.Diagnostics;

namespace NGB.OpenTelemetry.Http;

/// <summary>Keep a failed or slow check and its parents, without exporting routine child spans.</summary>
internal sealed class HealthProbe
{
    private const string Property = "NGB.HealthProbe";

    private volatile bool _keep;

    public static void Start(Activity activity)
    {
        if (activity.GetCustomProperty(Property) is null)
            activity.SetCustomProperty(Property, new HealthProbe());
    }

    public static void Inherit(Activity activity)
    {
        if (activity.Parent?.GetCustomProperty(Property) is HealthProbe probe)
            activity.SetCustomProperty(Property, probe);
    }

    public static bool IsRoutine(Activity activity)
    {
        if (activity.GetCustomProperty(Property) is not HealthProbe probe)
            return false;

        if (activity.Duration >= DiagnosticHealthProbe.SlowCheck || activity.Status == ActivityStatusCode.Error
            || activity.GetTagItem(TelemetryAttributes.ErrorType) is not null
            || activity.GetTagItem(DiagnosticAttributes.Outcome)
                is DiagnosticOutcomes.Error
                or DiagnosticOutcomes.Cancelled
                or DiagnosticOutcomes.Timeout
            || activity.Events.Any(item => item.Name == "exception"))
        {
            probe._keep = true;
        }

        if (activity.Source.Name is TelemetrySources.AspNetCore or TelemetrySources.HttpClient
            && activity.GetTagItem(TelemetryAttributes.HttpResponseStatusCode)
                is not (int and >= 200 and < 300 or long and >= 200 and < 300))
        {
            probe._keep = true;
        }

        return !probe._keep;
    }
}
