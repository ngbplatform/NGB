using System.Diagnostics.Metrics;
using NGB.Communications.Configuration;
using NGB.Communications.Delivery;
using NGB.Runtime.Communications;
using NGB.Tools.Diagnostics;
using NGB.Tools.Exceptions;

namespace NGB.BackgroundJobs.Communications;

internal sealed class CommunicationWorkerSettings : IDisposable
{
    private readonly Meter _metrics = new(DiagnosticSources.Communications);

    internal CommunicationWorkerSettings(
        Dictionary<NotificationDeliveryChannel, DeliveryOptions> channels,
        CommunicationProviders providers,
        TimeProvider clock)
    {
        Channels = channels;
        Gates = providers.Active.ToDictionary(
            x => x.Channel,
            x => new ProviderGate(channels[x.Channel], clock));
        _metrics.CreateObservableGauge(
            DiagnosticInstruments.CommunicationsProvider,
            () => Gates
                .Select(x =>
                    new Measurement<int>(
                        1,
                        new KeyValuePair<string, object?>(DiagnosticMetricTags.Channel, x.Key.ToString()),
                        new KeyValuePair<string, object?>(DiagnosticMetricTags.State, MetricState(x.Value.State)))));
    }

    public IReadOnlyDictionary<NotificationDeliveryChannel, DeliveryOptions> Channels { get; }

    public IReadOnlyDictionary<NotificationDeliveryChannel, ProviderGate> Gates { get; }

    internal static string MetricState(ProviderGateState state) => state switch
    {
        ProviderGateState.Closed => "closed",
        ProviderGateState.Open => "open",
        ProviderGateState.HalfOpen => "half_open",
        ProviderGateState.AuthenticationRequired => "authentication_required",
        _ => throw new NgbInvariantViolationException("The provider gate state has no metric label.")
    };

    public void Dispose() => _metrics.Dispose();
}
