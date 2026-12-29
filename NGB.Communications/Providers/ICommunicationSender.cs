using NGB.Communications.Delivery;

namespace NGB.Communications.Providers;

public interface ICommunicationSender<in TMessage>
{
    Task<CommunicationAttempt> SendAsync(TMessage message, CancellationToken ct);
}
