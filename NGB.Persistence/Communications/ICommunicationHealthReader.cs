using NGB.Communications.Providers;

namespace NGB.Persistence.Communications;

public sealed record DeliveryHealth(
    int Channel,
    long Ready,
    long Deferred,
    long Processing,
    long Blocked,
    long Stale,
    long Failed,
    long Unknown,
    DateTime? OldestReady)
{
    public const int RecentFailureWindowMinutes = 15;
}

public interface ICommunicationHealthReader
{
    Task<IReadOnlyList<DeliveryHealth>> ReadAsync(
        IReadOnlyCollection<CommunicationProvider> providers,
        DateTime now,
        CancellationToken ct);
}
