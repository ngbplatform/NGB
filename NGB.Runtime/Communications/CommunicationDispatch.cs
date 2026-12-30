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

        if (claim.Files.Count > 0 && channel != NotificationDeliveryChannel.Email)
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
        var sender = services.GetRequiredService(SenderType(channel));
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
                attempt = channel switch
                {
                    NotificationDeliveryChannel.Email => await ((IEmailSender)sender).SendAsync(
                        new EmailMessage(
                            $"{claim.Id:N}@{claim.SenderKey.Split('@')[^1]}",
                            claim.SenderKey,
                            claim.SenderName,
                            claim.ReplyTo,
                            claim.Address,
                            claim.RecipientName,
                            claim.Subject,
                            claim.BodyText,
                            claim.BodyHtml!,
                            attachments),
                        token),
                    NotificationDeliveryChannel.Sms => await ((ISmsSender)sender).SendAsync(
                        new(claim.Address, claim.BodyText),
                        token),
                    NotificationDeliveryChannel.Push => await ((IPushNotificationSender)sender).SendAsync(
                        new(
                            claim.Address,
                            claim.Subject,
                            claim.BodyText,
                            JsonSerializer.Deserialize<Dictionary<string, string>>(claim.Metadata ?? "{}") ?? []),
                        token),
                    NotificationDeliveryChannel.Messenger => await ((IMessengerSender)sender).SendAsync(
                        new(claim.Address, claim.BodyText),
                        token),
                    _ => throw new NgbInvariantViolationException("The resolved communication channel has no dispatch handler.")
                };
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

    public static Type SenderType(NotificationDeliveryChannel channel) => channel switch
    {
        NotificationDeliveryChannel.Email => typeof(IEmailSender),
        NotificationDeliveryChannel.Sms => typeof(ISmsSender),
        NotificationDeliveryChannel.Push => typeof(IPushNotificationSender),
        NotificationDeliveryChannel.Messenger => typeof(IMessengerSender),
        _ => throw new NgbArgumentOutOfRangeException(nameof(channel), channel, "An external delivery channel is required.")
    };
}