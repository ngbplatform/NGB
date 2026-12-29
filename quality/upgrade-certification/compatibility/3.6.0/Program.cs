using NGB.BackgroundJobs.Contracts;
using NGB.Contracts.WorkCenter;

var preference = new UpdateNotificationPreferenceDto("test.alert", NotificationChannel.InApp, true);
var (code, channel, enabled) = preference;
var now = DateTime.UtcNow;
IPlatformJobNotifier notifier = new ConsumerNotifier();
await notifier.NotifyAsync(new PlatformJobRunResult(code, "run", PlatformJobRunOutcome.Failed,
    now, now, 0, new Dictionary<string, long>(), null), CancellationToken.None);

if (!enabled || channel != NotificationChannel.InApp || (int)channel != 1)
    throw new InvalidOperationException("Legacy preference contract changed.");

foreach (var assembly in new[] { typeof(NotificationChannel).Assembly, typeof(IPlatformJobNotifier).Assembly })
    Console.WriteLine($"{assembly.GetName().Name} {System.Diagnostics.FileVersionInfo.GetVersionInfo(assembly.Location).FileVersion}");

internal sealed class ConsumerNotifier : IPlatformJobNotifier
{
    public Task NotifyAsync(PlatformJobRunResult result, CancellationToken cancellationToken)
    {
        if (!result.HasProblems || result.JobId != "test.alert")
            throw new InvalidOperationException("Legacy job contract changed.");

        return Task.CompletedTask;
    }
}
