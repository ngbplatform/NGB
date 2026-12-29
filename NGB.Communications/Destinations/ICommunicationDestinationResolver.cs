using NGB.Communications.Delivery;

namespace NGB.Communications.Destinations;

public interface ICommunicationDestinationResolver
{
    NotificationDeliveryChannel Channel { get; }

    Task<IReadOnlyList<CommunicationDestination>> ResolveAsync(IReadOnlyList<Guid> users, CancellationToken ct);
}
