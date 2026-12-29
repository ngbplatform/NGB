using NGB.Communications.Delivery;
using NGB.Communications.Destinations;
using NGB.Runtime.Communications;
using NGB.Tools.Exceptions;

namespace NGB.Runtime.WorkCenter;

internal sealed class WorkCenterDeliveryChannels
{
    private readonly CommunicationProviders _providers;
    private readonly Dictionary<NotificationDeliveryChannel, ICommunicationDestinationResolver> _resolvers = [];

    public WorkCenterDeliveryChannels(
        CommunicationProviders providers,
        IEnumerable<ICommunicationDestinationResolver> resolvers)
    {
        _providers = providers;
        foreach (var resolver in resolvers)
        {
            if (resolver.Channel is not (NotificationDeliveryChannel.Sms
                    or NotificationDeliveryChannel.Push
                    or NotificationDeliveryChannel.Messenger)
                || !_resolvers.TryAdd(resolver.Channel, resolver))
            {
                throw new NgbConfigurationViolationException($"Invalid or duplicate Work Center resolver for {resolver.Channel}.");
            }
        }
    }

    public bool IsAvailable(NotificationDeliveryChannel channel)
        => _providers.Find(channel) is not null && (channel == NotificationDeliveryChannel.Email || _resolvers.ContainsKey(channel));

    public void Validate(WorkCenterPreferenceDefinitionRegistry? definitions)
    {
        if (definitions is null)
            return;

        foreach (var definition in definitions.All)
        {
            foreach (var channel in definition.ExternalChannels.Keys)
            {
                if (_providers.Find(channel) is not null && !IsAvailable(channel))
                    throw new NgbConfigurationViolationException($"Work Center notification '{definition.Code}' requires a destination resolver for {channel}.");
            }
        }
    }

    public Task<IReadOnlyList<CommunicationDestination>> ResolveAsync(
        NotificationDeliveryChannel channel,
        IReadOnlyList<Guid> users,
        CancellationToken ct)
        => _resolvers[channel].ResolveAsync(users, ct);
}
