using NGB.Communications.Delivery;
using NGB.Core.Security;

namespace NGB.Persistence.Communications;

public sealed record DeliverySetting(
    Guid UserId,
    string Code,
    NotificationDeliveryChannel Channel,
    bool Enabled,
    long Version);

public interface IDeliveryPreferenceRepository
{
    Task<IReadOnlyList<DeliverySetting>> ReadAsync(IReadOnlyList<Guid> users, CancellationToken ct);

    async Task<IReadOnlyList<DeliverySetting>> ReadForNotificationAsync(
        IReadOnlyList<Guid> users,
        string code,
        IReadOnlyList<NotificationDeliveryChannel> channels,
        CancellationToken ct)
    {
        var settings = await ReadAsync(users, ct);

        return settings
            .Where(x => x.Code == code && channels.Contains(x.Channel))
            .ToArray();
    }

    Task<bool> SaveAsync(IReadOnlyList<DeliverySetting> updates, DateTime now, CancellationToken ct);

    Task<IReadOnlySet<Guid>> SelectAuthorizedAsync(
        IReadOnlyList<Guid> users,
        NgbPermissionKey permission,
        IReadOnlyCollection<string> administratorRoles,
        CancellationToken ct);
}
