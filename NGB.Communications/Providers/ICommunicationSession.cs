using NGB.Communications.Delivery;

namespace NGB.Communications.Providers;

/// <summary>Optional preflight with no message handoff. Null indicates the session is ready.</summary>
public interface ICommunicationSession
{
    Task<CommunicationAttempt?> PrepareAsync(CancellationToken ct);
}
