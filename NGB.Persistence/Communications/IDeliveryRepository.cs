using NGB.Communications.Delivery;
using NGB.Communications.Providers;

namespace NGB.Persistence.Communications;

public sealed record DeliveryFile(
    string StorageKey,
    bool Generated,
    string FileName,
    string ContentType,
    long SizeBytes,
    string? VersionTag);

public sealed class DeliveryClaim
{
    public Guid EventId { get; init; }
    public Guid? Id { get; init; }
    public Guid CommunicationId { get; init; }
    public int ClaimNumber { get; init; }
    public int AttemptCount { get; init; }
    public int PreparationFailures { get; init; }
    public bool TransmissionStarted { get; init; }
    public bool Terminal { get; init; }
    public bool ValidEvent { get; init; }
    public string? TraceParent { get; init; }
    public required string SenderKey { get; init; }
    public string? SenderName { get; init; }
    public string? ReplyTo { get; init; }
    public required string Address { get; init; }
    public string? RecipientName { get; init; }
    public required string Subject { get; init; }
    public required string BodyText { get; init; }
    public string? BodyHtml { get; init; }
    public string? Metadata { get; init; }
    public IReadOnlyList<DeliveryFile> Files { get; set; } = [];
}

public sealed record DeliveryResult(
    DeliveryStatus Status,
    string ReasonCode,
    DateTime? RetryAtUtc,
    bool CountAttempt,
    bool PreparationFailure,
    string? ProviderId = null)
{
    /// <summary>Only a live provider interaction supplies evidence for the circuit breaker.</summary>
    public AttemptOutcome? ProviderOutcome { get; init; }
}

public interface IDeliveryRepository
{
    Task<IReadOnlyList<DeliveryClaim>> ClaimAsync(
        CommunicationProvider provider,
        string consumer,
        int count,
        DateTime now,
        CancellationToken ct);

    Task<bool> BeginTransmissionAsync(DeliveryClaim claim, string consumer, DateTime now, CancellationToken ct);

    Task<bool> FinishAsync(
        DeliveryClaim claim,
        string consumer,
        DeliveryResult result,
        DateTime now,
        CancellationToken ct);
}
