namespace NGB.Communications.Delivery;

/// <summary>One handoff, with no internal retry. Only return a failure when non-acceptance is known.</summary>
public sealed record CommunicationAttempt(
    AttemptOutcome Outcome,
    string Code,
    string? ProviderId = null,
    TimeSpan? RetryAfter = null);
