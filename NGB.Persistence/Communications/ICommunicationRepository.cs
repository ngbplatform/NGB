using System.ComponentModel.DataAnnotations;
using NGB.Communications.Delivery;
using NGB.Contracts.BusinessObjects;

namespace NGB.Persistence.Communications;

public enum CommunicationSource
{
    [Display(Name = "Work Center")]
    WorkCenter = 1,

    [Display(Name = "Business Record")]
    BusinessObject = 2,

    [Display(Name = "Background Job")]
    PlatformJob = 3,

    [Display(Name = "Task")]
    Task = 4
}

public enum RecipientKind
{
    User = 1,
    Related = 2,
    Manual = 3,
    System = 4,
    Device = 5
}

public enum DeliveryStatus
{
    [Display(Name = "Queued")]
    Queued = 1,

    [Display(Name = "Processing")]
    Processing = 2,

    [Display(Name = "Retry Scheduled")]
    RetryScheduled = 3,

    [Display(Name = "Accepted")]
    Accepted = 4,

    [Display(Name = "Failed")]
    Failed = 5,

    [Display(Name = "Unknown")]
    Unknown = 6
}

public sealed record CommunicationOperation(
    Guid Id,
    string ActorKey,
    Guid? ActorUserId,
    CommunicationSource SourceKind,
    string SourceKey,
    string RequestKey,
    string Fingerprint,
    BusinessObjectRef? Object,
    long? ObjectVersion,
    Guid? ResendOf,
    Guid CorrelationId,
    Guid? CausationId,
    DateTime CreatedAtUtc);

public sealed record CommunicationSnapshot(
    Guid Id,
    NotificationDeliveryChannel Channel,
    string DefinitionCode,
    string TemplateCode,
    string TemplateVersion,
    string Subject,
    string BodyText,
    string? BodyHtml,
    string SenderKey,
    string? SenderName,
    string? ReplyTo,
    IReadOnlyDictionary<string, string> Metadata);

public sealed record DeliveryRequest(
    Guid Id,
    Guid CommunicationId,
    Guid EventId,
    string DeduplicationKey,
    string ProviderCode,
    RecipientKind RecipientKind,
    Guid? RecipientId,
    string DestinationKey,
    string? RecipientName,
    string Address,
    Guid? ResendOf);

public sealed record CommunicationReceipt(Guid Id, string Fingerprint, Guid[] DeliveryIds);

public interface ICommunicationRepository
{
    Task<CommunicationReceipt?> FindAsync(string actor, CommunicationSource source, string key, CancellationToken ct);
    Task<bool> LockActorAsync(string subject, Guid? userId, long accessVersion, CancellationToken ct);
    Task<bool> ReserveAsync(CommunicationOperation operation, CancellationToken ct);

    Task AppendAsync(
        CommunicationOperation operation,
        IReadOnlyList<CommunicationSnapshot> messages,
        IReadOnlyList<DeliveryRequest> deliveries,
        CancellationToken ct);
}

public interface ICommunicationOutbox
{
    Task AppendBatchAsync(
        CommunicationOperation operation,
        string consumer,
        IReadOnlyList<DeliveryRequest> deliveries,
        string? traceParent,
        CancellationToken ct);
}
