using Microsoft.Extensions.DependencyInjection;
using NGB.Application.Abstractions.Services;
using NGB.BackgroundJobs.Contracts;
using NGB.Communications.Delivery;
using NGB.Runtime.Communications;

namespace NGB.BackgroundJobs.Communications;

internal sealed record JobNotificationSettings(string[] Recipients, bool IncludeCancelled, bool IncludeSkippedOverlap);

internal sealed class CommunicationJobNotifier(
    IServiceScopeFactory scopes,
    CommunicationProviders providers,
    JobNotificationSettings settings)
    : IPlatformJobNotifier
{
    private static readonly TimeSpan EnqueueTimeout = TimeSpan.FromSeconds(5);

    public async Task NotifyAsync(PlatformJobRunResult result, CancellationToken cancellationToken)
    {
        if (!result.HasProblems
            || settings.Recipients.Length == 0
            || providers.Find(NotificationDeliveryChannel.Email) is null
            || (result.Outcome == PlatformJobRunOutcome.Cancelled && !settings.IncludeCancelled)
            || (result.Outcome == PlatformJobRunOutcome.SkippedOverlap && !settings.IncludeSkippedOverlap))
        {
            return;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(EnqueueTimeout);
        await using var scope = scopes.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<ICommunicationQueue>();
        var subject = $"Job {result.JobId} requires attention";
        var text = $"Job {result.JobId}, run {result.RunId}. {result.Outcome}. {result.FinishedUtc:O}. Duration {result.DurationMs} ms.";
        var targets = settings.Recipients.
            Select(address => new CommunicationRecipient(address.ToLowerInvariant(), address))
            .ToArray();

        await queue.EnqueueAsync(
            new EnqueueCommunicationRequest(
                CommunicationOrigin.PlatformJob,
                result.JobId,
                result.RunId,
                NotificationDeliveryChannel.Email,
                targets,
                subject, text),
            deadline.Token);
    }
}
