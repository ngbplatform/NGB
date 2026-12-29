using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NGB.BackgroundJobs.Communications;
using NGB.Communications.Storage;
using NGB.Persistence.Communications;
using NGB.Persistence.UnitOfWork;
using NGB.Tools.Exceptions;

namespace NGB.BackgroundJobs.Tests.Communications;

public sealed class MaintenanceTests
{
    private static readonly DateTime Now = new(2026, 12, 28, 11, 0, 0, DateTimeKind.Utc);
    private readonly Mock<ICommunicationMaintenanceRepository> _repository = new(MockBehavior.Strict);
    private readonly Mock<ICommunicationSnapshotStorage> _storage = new(MockBehavior.Strict);
    private readonly Mock<IUnitOfWork> _unit = new();

    [Theory]
    [InlineData(1, "*/1 * * * *")]
    [InlineData(30, "*/30 * * * *")]
    [InlineData(60, "0 * * * *")]
    [InlineData(240, "0 */4 * * *")]
    [InlineData(1440, "0 0 * * *")]
    public void Schedule_repeats_at_the_configured_interval(int minutes, string expected)
    {
        var options = new CommunicationMaintenanceOptions { IntervalMinutes = minutes };
        options.Schedule().Should().Be(expected);
    }

    [Theory]
    [InlineData(0, 1, 1, 0, 60)]
    [InlineData(1001, 1, 1, 0, 60)]
    [InlineData(1, 0, 1, 0, 60)]
    [InlineData(1, 101, 1, 0, 60)]
    [InlineData(1, 1, 0, 0, 60)]
    [InlineData(1, 1, 8761, 0, 60)]
    [InlineData(1, 1, 1, -1, 60)]
    [InlineData(1, 1, 1, 36501, 60)]
    [InlineData(1, 1, 1, 0, 0)]
    [InlineData(1, 1, 1, 0, 1441)]
    [InlineData(1, 1, 1, 0, 7)]
    [InlineData(1, 1, 1, 0, 16)]
    [InlineData(1, 1, 1, 0, 90)]
    public void Rejects_unsafe_limits_or_unrepresentable_intervals(int size, int batches, int hours, int days, int minutes)
    {
        var options = new CommunicationMaintenanceOptions
        {
            BatchSize = size,
            BatchesPerRun = batches,
            TemporaryAgeHours = hours,
            RetentionDays = days,
            IntervalMinutes = minutes
        };

        var schedule = () => options.Schedule();

        schedule.Should().Throw<NgbConfigurationViolationException>();
    }

    [Fact]
    public async Task Inactive_recurring_job_cannot_touch_storage_or_open_transactions()
    {
        await RunAsync(null);
        await RunAsync(new CommunicationMaintenanceOptions { Enabled = false });

        _repository.VerifyNoOtherCalls();
        _storage.VerifyNoOtherCalls();
        _unit.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(99, 1)]
    [InlineData(100, 10)]
    public async Task Retention_stops_after_a_partial_batch_or_the_configured_budget(int pruned, int batches)
    {
        _repository.Setup(x => x.PruneAsync(Now.AddDays(-365), Now, 100, default)).ReturnsAsync(pruned);

        await RunAsync(new CommunicationMaintenanceOptions(), hasStorage: false);

        _repository.Verify(x => x.PruneAsync(Now.AddDays(-365), Now, 100, default), Times.Exactly(batches));
        _unit.Verify(x => x.CommitAsync(default), Times.Exactly(batches));
        _storage.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Zero_retention_keeps_history_but_reclaims_temporary_files_and_respects_shared_references()
    {
        var options = new CommunicationMaintenanceOptions { RetentionDays = 0, BatchSize = 5 };
        var first = new SnapshotDeletion(Guid.NewGuid(), "unused", true);
        var second = new SnapshotDeletion(Guid.NewGuid(), "unused", true);
        var shared = new SnapshotDeletion(Guid.NewGuid(), "shared", false);
        var unavailable = new SnapshotDeletion(Guid.NewGuid(), "retry", true);
        _repository.Setup(x => x.ClaimFilesAsync(Now.AddHours(-24), Now, 5, default))
            .ReturnsAsync([first, second, shared, unavailable]);
        _storage.Setup(x => x.DeleteAsync("unused", default)).Returns(Task.CompletedTask);
        _storage.Setup(x => x.DeleteAsync("retry", default)).ThrowsAsync(new IOException());
        IReadOnlyList<Guid>? confirmed = null;
        _repository.Setup(x => x.ConfirmAsync(It.IsAny<IReadOnlyList<Guid>>(), default))
            .Callback<IReadOnlyList<Guid>, CancellationToken>((ids, _) => confirmed = ids)
            .Returns(Task.CompletedTask);

        await RunAsync(options);

        confirmed.Should().BeEquivalentTo([first.Id, second.Id, shared.Id]);
        _storage.Verify(x => x.DeleteAsync("unused", default), Times.Once);
        _storage.Verify(x => x.DeleteAsync("retry", default), Times.Once);
        _storage.VerifyNoOtherCalls();
        _repository.Verify(x => x.ClaimFilesAsync(Now.AddHours(-24), Now, 5, default), Times.Once);
        _unit.Verify(x => x.CommitAsync(default), Times.Exactly(2));
    }

    [Fact]
    public async Task Failed_deletions_are_not_confirmed_and_the_run_stays_bounded()
    {
        var options = new CommunicationMaintenanceOptions
        {
            RetentionDays = 0,
            TemporaryAgeHours = 48,
            BatchSize = 1,
            BatchesPerRun = 2
        };
        _repository.Setup(x => x.ClaimFilesAsync(Now.AddHours(-48), Now, 1, default))
            .ReturnsAsync(() => [new SnapshotDeletion(Guid.NewGuid(), "unavailable", true)]);
        _storage.Setup(x => x.DeleteAsync("unavailable", default)).ThrowsAsync(new IOException());

        await RunAsync(options);

        _repository.Verify(x => x.ClaimFilesAsync(Now.AddHours(-48), Now, 1, default), Times.Exactly(2));
        _repository.VerifyNoOtherCalls();
        _storage.Verify(x => x.DeleteAsync("unavailable", default), Times.Exactly(2));
    }

    [Fact]
    public async Task Shutdown_during_cleanup_propagates_without_confirmation()
    {
        using var stop = new CancellationTokenSource();
        var options = new CommunicationMaintenanceOptions { RetentionDays = 0 };
        _repository.Setup(x => x.ClaimFilesAsync(Now.AddHours(-24), Now, 100, stop.Token))
            .ReturnsAsync([new SnapshotDeletion(Guid.NewGuid(), "in-flight", true)]);
        _storage.Setup(x => x.DeleteAsync("in-flight", stop.Token)).Callback(stop.Cancel)
            .ThrowsAsync(new OperationCanceledException(stop.Token));

        var run = () => RunAsync(options, ct: stop.Token);

        await run.Should().ThrowAsync<OperationCanceledException>();
        _repository.Verify(x => x.ClaimFilesAsync(Now.AddHours(-24), Now, 100, stop.Token), Times.Once);
        _repository.VerifyNoOtherCalls();
    }

    private async Task RunAsync(CommunicationMaintenanceOptions? options, bool hasStorage = true, CancellationToken ct = default)
    {
        await using var provider = new ServiceCollection()
            .AddSingleton(_repository.Object)
            .AddSingleton(_unit.Object)
            .BuildServiceProvider();
        var clock = new Mock<TimeProvider>();
        clock.Setup(x => x.GetUtcNow()).Returns(new DateTimeOffset(Now));
        var job = new CommunicationMaintenance(provider.GetRequiredService<IServiceScopeFactory>(), clock.Object,
            NullLogger<CommunicationMaintenance>.Instance, options, hasStorage ? _storage.Object : null);

        await job.RunAsync(ct);
    }
}
