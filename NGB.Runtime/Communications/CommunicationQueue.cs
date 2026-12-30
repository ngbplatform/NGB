using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NGB.Communications.Delivery;
using NGB.Communications.Destinations;
using NGB.Communications.Messages;
using NGB.Communications.Providers;
using NGB.Contracts.BusinessObjects;
using NGB.Persistence.Communications;
using NGB.Persistence.UnitOfWork;
using NGB.Runtime.UnitOfWork;
using NGB.Tools.Diagnostics;
using NGB.Tools.Exceptions;

namespace NGB.Runtime.Communications;

public sealed record CommunicationContent(
    string Definition,
    string Template,
    string Version,
    string Subject,
    string Text,
    string? Html = null,
    IReadOnlyDictionary<string, string>? Metadata = null);

public sealed record CommunicationTarget(
    RecipientKind Kind,
    Guid? Id,
    string Key,
    string Address,
    string? Name,
    CommunicationContent Content);

public sealed record CommunicationCommand(
    CommunicationSource Source,
    string SourceKey,
    string ActorKey,
    string RequestKey,
    NotificationDeliveryChannel Channel,
    IReadOnlyList<CommunicationTarget> Targets,
    Guid? ActorUserId = null,
    Guid? CorrelationId = null,
    Guid? CausationId = null,
    BusinessObjectRef? Object = null,
    long? Version = null,
    Guid? ResendOf = null,
    string? Fingerprint = null);

public sealed class CommunicationConflictException() : NgbConflictException(
    "The communication request no longer matches the confirmed operation.",
    "ngb.communications.conflict");

public sealed class CommunicationProviders(IEnumerable<CommunicationProvider> providers)
{
    private const int MaxProviderCodeLength = 100;
    private const string ConsumerPrefix = "communications.";

    private readonly Dictionary<NotificationDeliveryChannel, CommunicationProvider> _providers = Index(providers);

    internal static Dictionary<NotificationDeliveryChannel, CommunicationProvider> Index(
        IEnumerable<CommunicationProvider> providers)
    {
        var result = new Dictionary<NotificationDeliveryChannel, CommunicationProvider>();

        foreach (var provider in providers)
        {
            if (!Enum.IsDefined(provider.Channel)
                || provider.Channel == NotificationDeliveryChannel.InApp
                || string.IsNullOrWhiteSpace(provider.Code)
                || provider.Code.Length > MaxProviderCodeLength
                || !provider.Code.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')
                || string.IsNullOrWhiteSpace(provider.SenderKey)
                || provider.SenderKey.Length > CommunicationMessageLimits.MaxSenderKeyLength
                || !CommunicationAddress.IsHeader(provider.SenderKey)
                || !result.TryAdd(provider.Channel, provider))
            {
                throw new NgbConfigurationViolationException("Invalid or duplicate communication provider.");
            }

            if (provider.AllowsAttachments && provider.Channel != NotificationDeliveryChannel.Email)
                throw new NgbConfigurationViolationException($"The {provider.Channel} message contract does not support attachments.");
        }

        return result;
    }

    public IReadOnlyCollection<CommunicationProvider> Active => _providers.Values;

    public CommunicationProvider? Find(NotificationDeliveryChannel channel)
        => _providers.GetValueOrDefault(channel);

    public static string Consumer(NotificationDeliveryChannel channel)
        => ConsumerPrefix + channel.ToString().ToLowerInvariant();
}

public sealed class CommunicationQueue(
    IUnitOfWork uow,
    ICommunicationRepository repository,
    ICommunicationOutbox outbox,
    CommunicationProviders providers,
    TimeProvider clock)
{
    private const int MaxRequestKeyLength = 200;
    private const int MaxDestinationLength = 2048;
    private const int SnapshotBatchSize = 100;
    private const int OutboxBatchSize = 500;

    internal const int DigestHexLength = SHA256.HashSizeInBytes * 2;

    public static string Digest<T>(T value)
        => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    public Task<CommunicationReceipt> EnqueueAsync(
        CommunicationCommand command,
        CancellationToken ct,
        Func<CommunicationOperation, IReadOnlyList<CommunicationSnapshot>, CancellationToken, Task>? onReserved = null)
        => uow.ExecuteInUowTransactionAsync(!uow.HasActiveTransaction, async token =>
        {
            using var measure = CommunicationDiagnostics.Measure("enqueue");
            var provider = providers.Find(command.Channel)
                ?? throw new NgbArgumentInvalidException(nameof(command.Channel), "Channel unavailable.");

            if (command.Targets.Count is < 1 or > CommunicationMessageLimits.MaxRecipients
                || string.IsNullOrWhiteSpace(command.RequestKey)
                || command.RequestKey.Length > MaxRequestKeyLength
                || !CommunicationAddress.IsHeader(command.RequestKey))
            {
                throw new NgbArgumentInvalidException(nameof(command), "Invalid communication request.");
            }

            var now = clock.GetUtcNow().UtcDateTime;
            var id = Guid.CreateVersion7();

            var operation = new CommunicationOperation(
                id,
                command.ActorKey,
                command.ActorUserId,
                command.Source,
                command.SourceKey,
                command.RequestKey,
                command.Fingerprint ?? Digest(command),
                command.Object,
                command.Version,
                command.ResendOf,
                command.CorrelationId ?? id,
                command.CausationId,
                now);

            if (!await repository.ReserveAsync(operation, token))
            {
                var existing = await repository.FindAsync(command.ActorKey, command.Source, command.RequestKey, token);
                if (existing is null || existing.Fingerprint != operation.Fingerprint)
                    throw new CommunicationConflictException();

                return existing;
            }

            var snapshots = new Dictionary<CommunicationContent, CommunicationSnapshot>();
            var targets = new HashSet<string>(StringComparer.Ordinal);
            var deliveries = new List<DeliveryRequest>(command.Targets.Count);

            foreach (var target in command.Targets)
            {
                if (!CommunicationAddress.IsDisplayName(target.Name)
                    || string.IsNullOrWhiteSpace(target.Address)
                    || target.Address.Length > MaxDestinationLength
                    || !CommunicationAddress.IsHeader(target.Address)
                    || string.IsNullOrWhiteSpace(target.Key)
                    || (command.Channel == NotificationDeliveryChannel.Email && !CommunicationAddress.IsMailbox(target.Address)))
                {
                    throw new NgbArgumentInvalidException(nameof(command.Targets), "Invalid destination.");
                }

                var key = Digest(new { target.Kind, target.Id, target.Key });
                if (!targets.Add(key))
                    throw new NgbArgumentInvalidException(nameof(command.Targets), "Duplicate destination.");

                var content = target.Content;
                if (!snapshots.TryGetValue(content, out var message))
                {
                    ValidateContent(content, command.Channel);

                    message = new CommunicationSnapshot(
                        Guid.CreateVersion7(),
                        command.Channel,
                        content.Definition,
                        content.Template,
                        content.Version,
                        content.Subject,
                        content.Text,
                        content.Html,
                        provider.SenderKey,
                        provider.FromName,
                        provider.ReplyTo,
                        content.Metadata ?? new Dictionary<string, string>());

                    snapshots.Add(content, message);
                }

                var deduplication = Digest(new
                {
                    command.ActorKey,
                    command.Source,
                    command.RequestKey,
                    command.Channel,
                    key
                });

                deliveries.Add(new DeliveryRequest(
                    Guid.CreateVersion7(),
                    message.Id,
                    Guid.CreateVersion7(),
                    deduplication,
                    provider.Code,
                    target.Kind,
                    target.Id,
                    key,
                    target.Name,
                    target.Address,
                    command.ResendOf));
            }

            var messages = snapshots.Values.ToArray();
            if (messages.Length <= SnapshotBatchSize)
            {
                await repository.AppendAsync(operation, messages, deliveries, token);
            }
            else
            {
                var byMessage = deliveries.ToLookup(x => x.CommunicationId);
                foreach (var batch in messages.Chunk(SnapshotBatchSize))
                {
                    var recipients = batch
                        .SelectMany(x => byMessage[x.Id])
                        .ToArray();

                    await repository.AppendAsync(operation, batch, recipients, token);
                }
            }

            foreach (var batch in deliveries.Chunk(OutboxBatchSize))
            {
                await outbox.AppendBatchAsync(
                    operation,
                    CommunicationProviders.Consumer(command.Channel),
                    batch,
                    Activity.Current?.Id,
                    token);
            }

            if (onReserved is not null)
                await onReserved(operation, messages, token);

            CommunicationDiagnostics.Queued.Add(deliveries.Count,
                new(DiagnosticMetricTags.Channel, command.Channel.ToString()),
                new(DiagnosticMetricTags.SourceKind, command.Source.ToString()),
                new(DiagnosticMetricTags.Operation, command.ResendOf.HasValue ? "resend" : "send"));

            return new CommunicationReceipt(id, operation.Fingerprint, deliveries
                .Select(x => x.Id)
                .Order()
                .ToArray());
        }, ct);

    private static void ValidateContent(CommunicationContent content, NotificationDeliveryChannel channel)
    {
        if (string.IsNullOrWhiteSpace(content.Text)
            || !CommunicationAddress.IsHeader(content.Subject)
            || Encoding.UTF8.GetByteCount(content.Subject) > CommunicationMessageLimits.MaxSubjectBytes
            || Encoding.UTF8.GetByteCount(content.Text) > CommunicationMessageLimits.MaxTextBytes
            || Encoding.UTF8.GetByteCount(content.Html ?? "") > CommunicationMessageLimits.MaxHtmlBytes
            || (channel == NotificationDeliveryChannel.Email
                && (string.IsNullOrWhiteSpace(content.Subject) || string.IsNullOrWhiteSpace(content.Html)))
            || JsonSerializer.SerializeToUtf8Bytes(content.Metadata).Length > CommunicationMessageLimits.MaxMetadataBytes)
        {
            throw new NgbArgumentInvalidException(nameof(content), "Invalid communication content.");
        }
    }
}
