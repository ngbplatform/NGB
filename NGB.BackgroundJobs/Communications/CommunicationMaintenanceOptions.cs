using Hangfire;
using NGB.Tools.Exceptions;

namespace NGB.BackgroundJobs.Communications;

public sealed class CommunicationMaintenanceOptions
{
    private const int MinutesPerHour = (int)TimeSpan.MinutesPerHour;
    private const int MinutesPerDay = (int)TimeSpan.MinutesPerDay;
    private const int MaxBatchSize = 1000;
    private const int MaxBatchesPerRun = 100;
    private const int MaxTemporaryAgeHours = 365 * TimeSpan.HoursPerDay;
    private const int MaxRetentionDays = 36_500;
    internal const int DefaultRetentionDays = 365;

    internal bool Enabled { get; init; } = true;
    public int BatchSize { get; init; } = 100;
    public int BatchesPerRun { get; init; } = 10;
    public int IntervalMinutes { get; init; } = MinutesPerHour;
    public int TemporaryAgeHours { get; init; } = TimeSpan.HoursPerDay;
    public int RetentionDays { get; set; } = DefaultRetentionDays;

    internal string Schedule()
    {
        if (BatchSize is < 1 or > MaxBatchSize
            || BatchesPerRun is < 1 or > MaxBatchesPerRun
            || TemporaryAgeHours is < 1 or > MaxTemporaryAgeHours
            || RetentionDays is < 0 or > MaxRetentionDays
            || IntervalMinutes is < 1 or > MinutesPerDay
            || MinutesPerDay % IntervalMinutes != 0
            || (IntervalMinutes < MinutesPerHour
                ? MinutesPerHour % IntervalMinutes != 0
                : IntervalMinutes % MinutesPerHour != 0))
        {
            throw new NgbConfigurationViolationException("Invalid communication retention or recurring schedule.");
        }

        return IntervalMinutes switch
        {
            MinutesPerHour => Cron.Hourly(),
            MinutesPerDay => Cron.Daily(),
            < MinutesPerHour => $"*/{IntervalMinutes} * * * *",
            _ => $"0 */{IntervalMinutes / MinutesPerHour} * * *"
        };
    }
}
