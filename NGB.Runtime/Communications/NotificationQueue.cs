using NGB.Application.Abstractions.Services;
using NGB.Communications.Delivery;
using NGB.Communications.Messages;
using NGB.Contracts.Communications;
using NGB.Persistence.Communications;
using NGB.Tools.Exceptions;

namespace NGB.Runtime.Communications;

internal sealed class NotificationQueue(CommunicationQueue queue) : ICommunicationQueue
{
    private const int MaxSourceKeyLength = 512;
    private const int MaxDefinitionLength = 200;
    private const string PlatformJobActor = "platform.jobs";
    private const string WorkCenterActor = "work-center";
    private const string PlatformJobDefinition = "platform.job";
    private const string NotificationTemplateVersion = "1";

    public async Task<CommunicationQueuedDto> EnqueueAsync(EnqueueCommunicationRequest request, CancellationToken ct)
    {
        if (request is null)
            throw new NgbArgumentRequiredException(nameof(request));

        if (string.IsNullOrWhiteSpace(request.SourceKey)
            || request.SourceKey.Length > MaxSourceKeyLength
            || string.IsNullOrWhiteSpace(request.EventKey)
            || request.Recipients is not { Count: > 0 and <= CommunicationMessageLimits.MaxRecipients }
            || request.Subject is null
            || string.IsNullOrWhiteSpace(request.Text))
        {
            throw Invalid();
        }

        var (source, actor) = request.Origin switch
        {
            CommunicationOrigin.PlatformJob => (CommunicationSource.PlatformJob, PlatformJobActor),
            CommunicationOrigin.WorkCenter => (CommunicationSource.WorkCenter, WorkCenterActor),
            CommunicationOrigin.Task => (CommunicationSource.Task, WorkCenterActor),
            _ => throw Invalid()
        };

        var system = source == CommunicationSource.PlatformJob;
        var definition = system ? PlatformJobDefinition : request.SourceKey;
        if (definition.Length > MaxDefinitionLength)
            throw Invalid();

        // Keep the identity of events already reserved by the job and Work Center producers.
        var key = system
            ? CommunicationQueue.Digest(new
                {
                    JobId = request.SourceKey,
                    RunId = request.EventKey,
                    Channel = request.Channel.ToString().ToLowerInvariant()
                })
            : CommunicationQueue.Digest(new
                {
                    Code = request.SourceKey,
                    DeduplicationKey = request.EventKey,
                    channel = request.Channel
                }
            );

        var html = ExternalChannelAttribute.For(request.Channel)?.RequiresHtml == true
            ? $"<p>{CommunicationTemplates.EncodeMessage(request.Text)}</p>"
            : null;

        var content = new CommunicationContent(
            definition,
            definition,
            NotificationTemplateVersion,
            request.Subject,
            request.Text,
            html,
            request.Metadata);
        var targets = new CommunicationTarget[request.Recipients.Count];

        for (var i = 0; i < targets.Length; i++)
        {
            var recipient = request.Recipients[i];
            if (recipient is null
                || recipient.UserId == Guid.Empty
                || (system ? recipient.UserId.HasValue : !recipient.UserId.HasValue))
            {
                throw Invalid();
            }

            targets[i] = new CommunicationTarget(
                system
                    ? RecipientKind.System
                    : RecipientKind.User,
                recipient.UserId,
                recipient.Key,
                recipient.Address,
                recipient.Name,
                content);
        }

        var command = new CommunicationCommand(
            source,
            request.SourceKey,
            actor,
            key,
            request.Channel,
            targets,
            CorrelationId: request.CorrelationId,
            CausationId: request.CausationId,
            Fingerprint: key);

        var receipt = await queue.EnqueueAsync(command, ct);

        return new CommunicationQueuedDto(receipt.Id, receipt.DeliveryIds, nameof(DeliveryStatus.Queued));
    }

    private static NgbArgumentInvalidException Invalid()
        => new("notification", "Invalid notification source or recipients.");
}
