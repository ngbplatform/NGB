using Microsoft.Extensions.Options;
using NGB.Application.Abstractions.Services;
using NGB.Communications.Delivery;
using NGB.Communications.Destinations;
using NGB.Core.AuditLog;
using NGB.Core.Security;
using NGB.Definitions.WorkCenter;
using NGB.Persistence.Communications;
using NGB.Runtime.Security;
using NGB.Tools.Diagnostics;

namespace NGB.Runtime.WorkCenter;

internal sealed class ExternalNotificationService(
    IDeliveryPreferenceRepository settings,
    IOptions<NgbAdministratorOptions> administrators,
    WorkCenterDeliveryChannels deliveryChannels,
    ICommunicationQueue queue)
{
    public async Task ProjectAsync(
        WorkCenterPreferenceDefinition definition,
        CreateNotificationRequest request,
        IReadOnlyList<PlatformUser> candidates,
        CancellationToken ct)
    {
        var channels = definition.ExternalChannels
            .Where(x => deliveryChannels.IsAvailable(x.Key))
            .ToArray();

        if (channels.Length == 0 || candidates.Count == 0)
            return;

        var permission = new NgbPermissionKey(
            request.Source.ResourceKind,
            request.Source.ResourceCode,
            NgbPermissionActions.View);

        var allowed = await settings.SelectAuthorizedAsync(
            candidates.Select(x => x.UserId).ToArray(),
            permission,
            administrators.Value.ApplicationRoleCodes.ToArray(),
            ct);

        if (allowed.Count == 0)
            return;

        var optional = channels
            .Where(x => x.Value != NotificationChannelMode.Mandatory)
            .Select(x => x.Key)
            .ToArray();

        IReadOnlyList<DeliverySetting> preferences = optional.Length == 0
            ? []
            : await settings.ReadForNotificationAsync(allowed.ToArray(), definition.Code, optional, ct);

        var configured = preferences
            .ToDictionary(x => (x.UserId, x.Channel), x => x.Enabled);

        foreach (var (channel, mode) in channels)
        {
            var users = candidates
                .Where(x => allowed.Contains(x.UserId)
                    && (mode == NotificationChannelMode.Mandatory
                        || configured.GetValueOrDefault((x.UserId, channel), mode == NotificationChannelMode.EnabledByDefault)))
                .ToDictionary(x => x.UserId);
            if (users.Count == 0)
                continue;

            IReadOnlyList<CommunicationDestination> contacts;
            if (channel == NotificationDeliveryChannel.Email)
            {
                contacts = users.Values.Where(x => CommunicationAddress.IsMailbox(x.Email))
                    .Select(x => new CommunicationDestination(x.UserId, x.UserId.ToString("N"), x.Email!))
                    .ToArray();
            }
            else
            {
                contacts = await deliveryChannels.ResolveAsync(channel, users.Keys.ToArray(), ct);
            }

            var subject = definition.DisplayName;
            var text = string.IsNullOrWhiteSpace(request.Body) ? request.Title : $"{request.Title}\n\n{request.Body}";
            var targets = contacts.Where(x => users.ContainsKey(x.UserId) && !string.IsNullOrWhiteSpace(x.Address))
                .DistinctBy(x => (x.UserId, x.Key))
                .Select(x => new CommunicationRecipient(x.Key, x.Address, x.UserId))
                .ToArray();
            var missing = users.Count - targets.Select(x => x.UserId).Distinct().Count();

            if (missing > 0)
            {
                CommunicationDiagnostics.Skipped.Add(
                    missing,
                    new(DiagnosticMetricTags.Channel, channel.ToString()),
                    new(DiagnosticMetricTags.RejectionReason, "missing_contact"));
            }

            if (targets.Length == 0)
                continue;

            await queue.EnqueueAsync(new EnqueueCommunicationRequest(CommunicationOrigin.WorkCenter, definition.Code,
                request.DeduplicationKey, channel, targets, subject, text, request.CorrelationId, request.CausationId), ct);
        }
    }
}
