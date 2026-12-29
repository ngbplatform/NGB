namespace NGB.BackgroundJobs.Contracts;

/// <summary>
/// Best-effort notification hook for platform background job runs.
///
/// The default implementation is a no-op. When enabled, the Communications worker
/// queues email for runs marked by <see cref="PlatformJobRunResult.HasProblems"/>.
/// An application can register its own notifier before worker registration.
/// </summary>
public interface IPlatformJobNotifier
{
    Task NotifyAsync(PlatformJobRunResult result, CancellationToken cancellationToken);
}
