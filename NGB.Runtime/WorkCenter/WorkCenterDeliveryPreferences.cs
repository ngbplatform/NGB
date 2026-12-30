using NGB.Communications.Delivery;
using NGB.Communications.Destinations;
using NGB.Contracts.WorkCenter;
using NGB.Definitions.WorkCenter;
using NGB.Persistence.Communications;
using NGB.Runtime.Communications;
using NGB.Runtime.UnitOfWork;
using NGB.Tools.Exceptions;
using NGB.Tools.Extensions;

namespace NGB.Runtime.WorkCenter;

internal sealed partial class WorkCenterQueryService
{
    public async Task<IReadOnlyList<NotificationDeliveryPreferenceDto>> GetDeliveryPreferencesAsync(CancellationToken ct)
    {
        var access = await GetAccessAsync(ct);
        return await ReadDeliveryPreferencesAsync(access, ct);
    }

    private async Task<IReadOnlyList<NotificationDeliveryPreferenceDto>> ReadDeliveryPreferencesAsync(
        WorkCenterAccess access,
        CancellationToken ct)
    {
        if (deliveryPreferences is null || deliveryChannels is null || platformUsers is null)
            throw new NgbArgumentInvalidException("channel", "External preferences are unavailable.");

        var current = (await deliveryPreferences.ReadAsync([access.UserId], ct)).ToDictionary(x => (x.Code, x.Channel));
        var user = (await platformUsers.GetByIdsAsync([access.UserId], ct)).GetValueOrDefault(access.UserId);
        var result = new List<NotificationDeliveryPreferenceDto>();

        foreach (var definition in definitions.All.Where(x => IsApplicableToRoles(x, access.Roles)))
        {
            if (definition.SupportedChannels.Contains(Core.WorkCenter.NotificationChannel.InApp))
                Add(NotificationDeliveryChannel.InApp, definition.DefaultEnabled, definition.UserCanDisable, definition.IsMandatory);

            foreach (var (channel, mode) in definition.ExternalChannels.OrderBy(x => x.Key))
            {
                if (deliveryChannels.IsAvailable(channel))
                {
                    Add(
                        channel,
                        mode != NotificationChannelMode.DisabledByDefault,
                        mode != NotificationChannelMode.Mandatory,
                        mode == NotificationChannelMode.Mandatory);
                }
            }

            void Add(NotificationDeliveryChannel channel, bool enabled, bool editable, bool mandatory)
            {
                current.TryGetValue((definition.Code, channel), out var preference);
                var unavailable = channel == NotificationDeliveryChannel.Email && !CommunicationAddress.IsMailbox(user?.Email);
                result.Add(new NotificationDeliveryPreferenceDto(
                    definition.Code,
                    (WorkCenterPreferenceKind)definition.Kind,
                    definition.DisplayName,
                    definition.Category,
                    channel.ToString(),
                    mandatory || (preference?.Enabled ?? enabled),
                    enabled,
                    editable,
                    mandatory,
                    definition.Description,
                    preference?.Version ?? 0,
                    unavailable ? "missing_email" : null)
                {
                    ChannelLabel = channel.ToDisplay()
                });
            }
        }

        return result;
    }

    public async Task UpdateDeliveryPreferencesAsync(UpdateDeliveryPreferencesDto request, CancellationToken ct)
    {
        if (request.Preferences is null || request.Preferences.Count > MaxPreferenceUpdates)
            throw new NgbArgumentInvalidException(nameof(request), "Invalid delivery preference count.");

        var userId = await uow.ExecuteInUowTransactionAsync(async token =>
        {
            var access = await GetAccessAsync(token);
            var available = (await ReadDeliveryPreferencesAsync(access, token)).ToDictionary(x => (x.Code, x.Channel));
            var updates = new List<DeliverySetting>();

            foreach (var item in request.Preferences)
            {
                if (item is null
                    || !available.Remove((item.Code, item.Channel), out var row)
                    || row.IsMandatory
                    || !row.UserCanDisable
                    || item.Version < 0
                    || (item.IsEnabled && row.UnavailableReason is not null))
                {
                    throw new NgbArgumentInvalidException(nameof(request), "Invalid delivery preference.");
                }

                if (item.Version != row.Version)
                    throw new CommunicationConflictException();

                updates.Add(new DeliverySetting(
                    access.UserId,
                    item.Code,
                    Enum.Parse<NotificationDeliveryChannel>(item.Channel),
                    item.IsEnabled,
                    row.Version));
            }

            if (!await deliveryPreferences!.SaveAsync(updates, timeProvider.GetUtcNow().UtcDateTime, token))
                throw new CommunicationConflictException();

            return access.UserId;
        }, ct);

        await NotifyChangedAsync([userId], ct);
    }
}
