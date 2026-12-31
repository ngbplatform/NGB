using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NGB.Attachments;
using NGB.Communications.Configuration;
using NGB.Communications.Delivery;
using NGB.Communications.Messages;
using NGB.Communications.Providers;
using NGB.Communications.Storage;
using NGB.Persistence.Communications;
using NGB.Tools.Diagnostics;
using NGB.Tools.Exceptions;

namespace NGB.Runtime.Communications;

public sealed class CommunicationDispatch(IServiceProvider services, DeliveryPolicy policy, TimeProvider clock)
{
    private static readonly Dictionary<Type, Handler> Handlers = new Handler[]
    {
        Handler.For<IEmailSender, EmailMessage>((claim, attachments) => new(
            $"{claim.Id:N}@{claim.SenderKey.Split('@')[^1]}",
            claim.SenderKey,
            claim.SenderName,
            claim.ReplyTo,
            claim.Address,
            claim.RecipientName,
            claim.Subject,
            claim.BodyText,
            claim.BodyHtml!,
            attachments)),
        Handler.For<ISmsSender, SmsMessage>((claim, _) => new(claim.Address, claim.BodyText)),
        Handler.For<IPushNotificationSender, PushMessage>((claim, _) => new(
            claim.Address,
            claim.Subject,
            claim.BodyText,
            JsonSerializer.Deserialize<Dictionary<string, string>>(claim.Metadata ?? "{}") ?? [])),
        Handler.For<IMessengerSender, MessengerMessage>((claim, _) => new(claim.Address, claim.BodyText))
    }.ToDictionary(handler => handler.SenderType);

    public async Task<DeliveryResult> SendAsync(
        DeliveryClaim claim,
        NotificationDeliveryChannel channel,
        DeliveryOptions options,
        Func<CancellationToken, Task<bool>> beginTransmission,
        CancellationToken ct)
    {
        if (claim.TransmissionStarted)
        {
            return new(
                DeliveryStatus.Unknown,
                DeliveryReasonCodes.HandoffUnknown,
                null,
                true,
                false);
        }

        if (!claim.ValidEvent || claim.Terminal)
        {
            return new(
                DeliveryStatus.Failed,
                DeliveryReasonCodes.InvalidDispatch,
                null,
                false,
                false);
        }

        if (claim.Files.Count > 0 && ExternalChannelAttribute.For(channel)?.SupportsAttachments != true)
        {
            return new(
                DeliveryStatus.Failed,
                DeliveryReasonCodes.AttachmentsUnsupported,
                null,
                false,
                false);
        }

        if (ExceedsAttachmentLimits(claim.Files, options))
        {
            return new(
                DeliveryStatus.Failed,
                DeliveryReasonCodes.AttachmentLimit,
                null,
                false,
                false);
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
        var token = deadline.Token;
        var handler = ResolveHandler(channel);
        var sender = services.GetRequiredService(handler.SenderType);
        var streams = new List<Stream>(claim.Files.Count);
        try
        {
            var attachments = new List<EmailAttachment>(claim.Files.Count);
            try
            {
                foreach (var file in claim.Files)
                {
                    using var measure = CommunicationDiagnostics.Measure("attachment");
                    var stream = file.Generated
                        ? await services.GetRequiredService<ICommunicationSnapshotStorage>()
                            .OpenReadAsync(file.StorageKey, file.SizeBytes, token)
                        : await services.GetRequiredService<ISealedAttachmentReader>()
                            .OpenReadAsync(file.StorageKey, file.SizeBytes, token);
                    streams.Add(stream);
                    if (!await SnapshotIntegrity.MatchesAsync(stream, file.SizeBytes, file.VersionTag, token))
                    {
                        return new(
                            DeliveryStatus.Failed,
                            DeliveryReasonCodes.InvalidSnapshot,
                            null,
                            false,
                            true);
                    }

                    attachments.Add(new EmailAttachment(
                        file.FileName,
                        file.ContentType,
                        file.SizeBytes,
                        _ => Task.FromResult(stream)));
                }
            }
            catch (Exception error) when (CommunicationSnapshotErrors.IsPermanent(error))
            {
                ct.ThrowIfCancellationRequested();

                return new(
                    DeliveryStatus.Failed,
                    DeliveryReasonCodes.InvalidSnapshot,
                    null,
                    false,
                    true);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                return policy.Resolve(
                    claim,
                    new(
                        AttemptOutcome.TemporaryFailure,
                        DeliveryReasonCodes.AttachmentUnavailable),
                    options,
                    true);
            }

            if (sender is ICommunicationSession session)
            {
                var failure = await session.PrepareAsync(token);

                ct.ThrowIfCancellationRequested();

                if (failure is not null)
                    return policy.Resolve(claim, failure, options, sender as ICommunicationDiagnosticCodes);
            }

            token.ThrowIfCancellationRequested();

            if (!await beginTransmission(token))
            {
                return new(
                    DeliveryStatus.RetryScheduled,
                    DeliveryReasonCodes.OwnershipLost,
                    clock.GetUtcNow().UtcDateTime,
                    false,
                    false);
            }

            CommunicationAttempt attempt;
            try
            {
                using var measure = CommunicationDiagnostics.Measure("provider");
                attempt = await handler.Send(sender, claim, attachments, token);
            }
            catch
            {
                attempt = new(AttemptOutcome.Unknown, DeliveryReasonCodes.HandoffUnknown);
            }

            return policy.Resolve(claim, attempt, options, sender as ICommunicationDiagnosticCodes);
        }
        finally
        {
            foreach (var stream in streams)
            {
                await stream.DisposeAsync();
            }
        }
    }

    private static bool ExceedsAttachmentLimits(IReadOnlyList<DeliveryFile> files, DeliveryOptions options)
    {
        if (files.Count > options.MaxAttachments)
            return true;

        var remaining = options.MaxAttachmentsSizeBytes;
        foreach (var file in files)
        {
            if (file.SizeBytes < 0 || file.SizeBytes > remaining)
                return true;

            remaining -= file.SizeBytes;
        }

        return false;
    }

    public static Type SenderType(NotificationDeliveryChannel channel) => ResolveHandler(channel).SenderType;

    private static Handler ResolveHandler(NotificationDeliveryChannel channel)
    {
        var senderType = ExternalChannelAttribute.For(channel)?.SenderType
            ?? throw new NgbArgumentOutOfRangeException(nameof(channel), channel, "An external delivery channel is required.");

        return Handlers[senderType];
    }

    private delegate Task<CommunicationAttempt> SendMessage(
        object sender,
        DeliveryClaim claim,
        IReadOnlyList<EmailAttachment> attachments,
        CancellationToken ct);

    private sealed record Handler(Type SenderType, SendMessage Send)
    {
        public static Handler For<TSender, TMessage>(Func<DeliveryClaim, IReadOnlyList<EmailAttachment>, TMessage> createMessage)
            where TSender : ICommunicationSender<TMessage>
            => new(typeof(TSender), (sender, claim, attachments, ct) => ((TSender)sender).SendAsync(createMessage(claim, attachments), ct));
    }
}
