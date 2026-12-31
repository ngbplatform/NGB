using FluentAssertions;
using Hangfire;
using Hangfire.Common;
using Microsoft.Extensions.Logging.Abstractions;
using NGB.BackgroundJobs.Catalog;
using NGB.BackgroundJobs.Communications;
using NGB.BackgroundJobs.Contracts;
using NGB.BackgroundJobs.Infrastructure;

namespace NGB.BackgroundJobs.Tests;

public sealed class NgbHangfireRecurringJobsHostedService_P0Tests
{
    [Fact]
    public async Task StartAsync_SchedulesEnabledJob_AndRemovesOthers()
    {
        var manager = new RecordingRecurringJobManager();
        var jobId = PlatformJobCatalog.PlatformSchemaValidate;

        var scheduleProvider = new DictionaryScheduleProvider(new Dictionary<string, JobSchedule>
        {
            [jobId] = new JobSchedule(jobId, Cron: "0 2 * * *", Enabled: true, TimeZoneId: "UTC")
        });

        var svc = new PlatformHangfireRecurringJobsHostedService(
            manager,
            scheduleProvider,
            NullLogger<PlatformHangfireRecurringJobsHostedService>.Instance);

        await svc.StartAsync(CancellationToken.None);

        manager.Added.Should().ContainSingle(x =>
            x.JobId == jobId &&
            x.Cron == "0 2 * * *" &&
            x.TimeZone == TimeZoneInfo.Utc);

        manager.Removed.Should().HaveCount(PlatformJobCatalog.All.Count - 1);
        manager.Removed.Should().NotContain(jobId);
        manager.Added.Should().NotContain(x => x.JobId == CommunicationMaintenance.JobId);
        manager.Removed.Should().NotContain(CommunicationMaintenance.JobId);
    }

    [Fact]
    public async Task StartAsync_FallsBackToUtc_WhenTimeZoneIsUnknown()
    {
        var manager = new RecordingRecurringJobManager();
        var jobId = PlatformJobCatalog.PlatformSchemaValidate;

        var scheduleProvider = new DictionaryScheduleProvider(new Dictionary<string, JobSchedule>
        {
            [jobId] = new JobSchedule(jobId, Cron: "0 2 * * *", Enabled: true, TimeZoneId: "NotATimeZone")
        });

        var svc = new PlatformHangfireRecurringJobsHostedService(
            manager,
            scheduleProvider,
            NullLogger<PlatformHangfireRecurringJobsHostedService>.Instance);

        await svc.StartAsync(CancellationToken.None);

        manager.Added.Should().ContainSingle(x => x.JobId == jobId);
        manager.Added[0].TimeZone.Should().Be(TimeZoneInfo.Utc);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StartAsync_RespectsCommunicationMaintenanceConfiguration(bool enabled)
    {
        var manager = new RecordingRecurringJobManager();
        var service = new PlatformHangfireRecurringJobsHostedService(
            manager,
            new DictionaryScheduleProvider(new Dictionary<string, JobSchedule>()),
            BackgroundJobCatalog.FromJobIds(PlatformJobCatalog.All),
            NullLogger<PlatformHangfireRecurringJobsHostedService>.Instance,
            new CommunicationMaintenanceOptions { Enabled = enabled, IntervalMinutes = 15 });

        await service.StartAsync(default);
        await service.StopAsync(default);

        manager.Removed.Should().Contain(PlatformJobCatalog.All);
        if (enabled)
        {
            manager.Added.Should().ContainSingle().Which.Should().Be(
                new AddCall(CommunicationMaintenance.JobId, "*/15 * * * *", TimeZoneInfo.Utc));
            manager.Removed.Should().NotContain(CommunicationMaintenance.JobId);
        }
        else
        {
            manager.Added.Should().BeEmpty();
            manager.Removed.Should().Contain(CommunicationMaintenance.JobId);
        }
    }

    private sealed record AddCall(string JobId, string Cron, TimeZoneInfo TimeZone);

    private sealed class RecordingRecurringJobManager : IRecurringJobManager
    {
        public List<AddCall> Added { get; } = new();
        public List<string> Removed { get; } = new();

        // Hangfire 1.8 exposes AddOrUpdate via RecurringJobOptions. Some older API variants used TimeZoneInfo (+ optional queue).
        // Implement both signatures to keep this unit-test fake resilient across minor package variations.
        public void AddOrUpdate(string recurringJobId, Job job, string cronExpression, RecurringJobOptions options)
        {
            Added.Add(new AddCall(recurringJobId, cronExpression, options.TimeZone ?? TimeZoneInfo.Utc));
        }

        public void AddOrUpdate(string recurringJobId, Job job, string cronExpression, TimeZoneInfo timeZone)
        {
            Added.Add(new AddCall(recurringJobId, cronExpression, timeZone));
        }

        public void AddOrUpdate(string recurringJobId, Job job, string cronExpression, TimeZoneInfo timeZone, string queue)
        {
            Added.Add(new AddCall(recurringJobId, cronExpression, timeZone));
        }

        public void RemoveIfExists(string recurringJobId)
        {
            Removed.Add(recurringJobId);
        }

        public void Trigger(string recurringJobId)
        {
            throw new NotSupportedException("Trigger is not used by these unit tests.");
        }
    }

    private sealed class DictionaryScheduleProvider : IJobScheduleProvider
    {
        private readonly IReadOnlyDictionary<string, JobSchedule> _schedules;

        public DictionaryScheduleProvider(IReadOnlyDictionary<string, JobSchedule> schedules)
        {
            _schedules = schedules;
        }

        public JobSchedule? GetSchedule(string jobId)
        {
            if (_schedules.TryGetValue(jobId, out var s))
                return s;
            return null;
        }
    }
}
