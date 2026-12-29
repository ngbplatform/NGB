using System.Diagnostics.Metrics;
using NGB.Communications.Configuration;
using NGB.Communications.Delivery;
using NGB.Runtime.Communications;
using NGB.Tools.Diagnostics;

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
            "ngb.communications.provider",
            () => Gates
                .Select(x => 
                    new Measurement<int>(
                        1,
                        new KeyValuePair<string, object?>("channel", x.Key.ToString()),
                        new KeyValuePair<string, object?>("state", x.Value.State))));
    }

    public IReadOnlyDictionary<NotificationDeliveryChannel, DeliveryOptions> Channels { get; }

    public IReadOnlyDictionary<NotificationDeliveryChannel, ProviderGate> Gates { get; }

    public void Dispose() => _metrics.Dispose();
}
