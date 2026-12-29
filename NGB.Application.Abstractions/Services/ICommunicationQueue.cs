using NGB.Communications.Delivery;
using NGB.Contracts.Communications;

namespace NGB.Application.Abstractions.Services;

public enum CommunicationOrigin
{
    WorkCenter = 1,
    PlatformJob = 2,
    Task = 3
}

public sealed record CommunicationRecipient(string Key, string Address, Guid? UserId = null, string? Name = null);

/// <summary>One authorized event per source and channel. Retries reuse the original event key.</summary>
public sealed record EnqueueCommunicationRequest(
    CommunicationOrigin Origin,
    string SourceKey,
    string EventKey,
    NotificationDeliveryChannel Channel,
    IReadOnlyList<CommunicationRecipient> Recipients,
    string Subject,
    string Text,
    Guid? CorrelationId = null,
    Guid? CausationId = null,
    IReadOnlyDictionary<string, string>? Metadata = null);

/// <summary>
/// Queues an automatic notification for recipients authorized by the calling application.
/// Use ICommunicationService for user-confirmed business messages and resends.
/// </summary>
public interface ICommunicationQueue
{
    Task<CommunicationQueuedDto> EnqueueAsync(EnqueueCommunicationRequest request, CancellationToken ct);
}
