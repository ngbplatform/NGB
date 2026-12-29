using NGB.Communications.Configuration;
using NGB.Communications.Delivery;
using NGB.Communications.Providers;
using NGB.Persistence.Communications;

namespace NGB.Runtime.Communications;

public sealed class DeliveryPolicy(TimeProvider clock, Random jitter)
{
    private const int MaxDiagnosticCodeLength = 100;
    private const int MaxProviderIdLength = 128;
    private const double JitterFraction = 0.20;

    private static readonly TimeSpan InitialRetryDelay = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromHours(1);

    public DeliveryResult Resolve(
        DeliveryClaim claim,
        CommunicationAttempt attempt,
        DeliveryOptions options,
        bool preparation = false)
        => Resolve(claim, attempt, options, null, preparation);

    internal DeliveryResult Resolve(
        DeliveryClaim claim,
        CommunicationAttempt attempt,
        DeliveryOptions options,
        ICommunicationDiagnosticCodes? diagnostics,
        bool preparation = false)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (attempt.Outcome == AttemptOutcome.AuthenticationRequired)
        {
            return new(
                DeliveryStatus.RetryScheduled,
                DeliveryReasonCodes.AuthenticationRequired,
                now,
                false,
                false)
            {
                ProviderOutcome = AttemptOutcome.AuthenticationRequired
            };
        }

        var reason = attempt.Code switch
        {
            DeliveryReasonCodes.AttachmentUnavailable
                or DeliveryReasonCodes.InvalidSnapshot
                or DeliveryReasonCodes.HandoffUnknown => attempt.Code,
            { Length: > 0 and <= MaxDiagnosticCodeLength } code when CanRecord(code, diagnostics) => code,
            _ => attempt.Outcome switch
            {
                AttemptOutcome.Accepted => DeliveryReasonCodes.Accepted,
                AttemptOutcome.TemporaryFailure => DeliveryReasonCodes.TemporaryFailure,
                AttemptOutcome.PermanentFailure => DeliveryReasonCodes.PermanentFailure,
                AttemptOutcome.ProviderUnavailable => DeliveryReasonCodes.ProviderUnavailable,
                _ => DeliveryReasonCodes.Unknown
            }
        };

        var number = (preparation ? claim.PreparationFailures : claim.AttemptCount) + 1;
        var status = attempt.Outcome switch
        {
            AttemptOutcome.Accepted => DeliveryStatus.Accepted,
            AttemptOutcome.PermanentFailure => DeliveryStatus.Failed,
            AttemptOutcome.TemporaryFailure or AttemptOutcome.ProviderUnavailable =>
                number >= options.MaxAttempts ? DeliveryStatus.Failed : DeliveryStatus.RetryScheduled,
            _ => DeliveryStatus.Unknown
        };

        DateTime? retry = status == DeliveryStatus.RetryScheduled
            ? now + RetryDelay(number, attempt.RetryAfter)
            : null;

        var providerId = attempt.ProviderId is { Length: > 0 and <= MaxProviderIdLength } id
            && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')
            ? id
            : null;

        return new(status, reason, retry, !preparation, preparation, providerId)
        {
            ProviderOutcome = preparation ? null : attempt.Outcome
        };
    }

    private TimeSpan RetryDelay(int attempt, TimeSpan? retryAfter)
    {
        // Double the delay for each retry, cap it before jitter and respect the same ceiling for provider hints.
        var exponential = Math.ScaleB(InitialRetryDelay.TotalSeconds, attempt - 1);
        var multiplier = 1 + JitterFraction * (2 * jitter.NextDouble() - 1);
        var seconds = Math.Min(exponential, MaxRetryDelay.TotalSeconds) * multiplier;
        var requested = Math.Max(seconds, retryAfter?.TotalSeconds ?? 0);

        return TimeSpan.FromSeconds(Math.Min(requested, MaxRetryDelay.TotalSeconds));
    }

    private static bool CanRecord(string code, ICommunicationDiagnosticCodes? diagnostics)
    {
        if (diagnostics is null || !code.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
            return false;

        try
        {
            return diagnostics.IsSafeCode(code);
        }
        catch (Exception)
        {
            // A diagnostic failure must never discard a completed provider handoff.
            return false;
        }
    }
}
