using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NGB.Api.WorkCenter;
using NGB.Application.Abstractions.Services;
using NGB.Runtime.Observability;
using NGB.Tools.Diagnostics;
using Xunit;

namespace NGB.Runtime.Tests.Observability;

[Collection(TelemetrySerialCollection.Name)]
public sealed class WorkCenterMetricsHostedServiceTests
{
    [Fact]
    public void Only_a_metrics_host_registers_the_reader_loop_and_only_once()
    {
        var disabled = new ServiceCollection();
        disabled.AddNgbWorkCenterOutboxProcessing();
        disabled.Should().NotContain(descriptor => descriptor.ImplementationType == typeof(WorkCenterMetricsHostedService));

        var enabled = new ServiceCollection();
        enabled.AddSingleton(new NgbMetricsEnabled());
        enabled.AddNgbWorkCenterOutboxProcessing();
        enabled.AddNgbWorkCenterOutboxProcessing();

        enabled.Should().ContainSingle(descriptor => descriptor.ImplementationType == typeof(WorkCenterMetricsHostedService));
        enabled.Should().ContainSingle(descriptor => descriptor.ServiceType == typeof(WorkCenterOperationalMetrics));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Refresh_does_not_depend_on_an_http_health_request(bool failure)
    {
        var clock = TimeProvider.System;
        using var snapshot = new WorkCenterOperationalMetrics(clock);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new Mock<IWorkCenterOperationalHealthReader>();
        reader.Setup(service => service.ReadAsync(It.IsAny<CancellationToken>())).Returns(() =>
        {
            if (failure)
            {
                completed.TrySetResult();
                throw new InvalidOperationException("offline");
            }

            var health = new WorkCenterOperationalHealthSnapshot(3, 1, 901, 10, 2);
            snapshot.Publish(health);
            completed.TrySetResult();
            return Task.FromResult(health);
        });

        var services = new ServiceCollection();
        services.AddSingleton(reader.Object);
        await using var provider = services.BuildServiceProvider();
        using var worker = CreateWorker(provider, snapshot);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await worker.StartAsync(timeout.Token);
        await completed.Task.WaitAsync(timeout.Token);
        await worker.StopAsync(timeout.Token);

        reader.Verify(service => service.ReadAsync(It.IsAny<CancellationToken>()), Times.Once);
        snapshot.IsDue.Should().Be(failure);
    }

    [Fact]
    public async Task A_failed_read_is_retried_on_the_next_tick_and_a_fresh_snapshot_suppresses_polling()
    {
        var clock = new ImmediateRetryClock();
        using var snapshot = new WorkCenterOperationalMetrics(clock);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new Mock<IWorkCenterOperationalHealthReader>();
        var attempts = 0;
        reader.Setup(service => service.ReadAsync(It.IsAny<CancellationToken>())).Returns(() =>
        {
            if (++attempts == 1)
                throw new IOException("offline");

            var health = new WorkCenterOperationalHealthSnapshot(1, 0, 45, 3, 1);
            snapshot.Publish(health);
            completed.SetResult();
            return Task.FromResult(health);
        });
        await using var provider = new ServiceCollection().AddSingleton(reader.Object).BuildServiceProvider();
        using var worker = new WorkCenterMetricsHostedService(
            provider.GetRequiredService<IServiceScopeFactory>(), snapshot, clock,
            NullLogger<WorkCenterMetricsHostedService>.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        await worker.StartAsync(timeout.Token);
        await completed.Task.WaitAsync(timeout.Token);
        await clock.ThirdDelay.Task.WaitAsync(timeout.Token);
        await worker.StopAsync(timeout.Token);

        reader.Verify(service => service.ReadAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
        snapshot.IsDue.Should().BeFalse();
    }

    private sealed class ImmediateRetryClock : TimeProvider
    {
        private int _calls;
        public TaskCompletionSource ThirdDelay { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            dueTime.Should().Be(TimeSpan.FromSeconds(30));
            if (++_calls < 3)
                return System.CreateTimer(callback, state, TimeSpan.Zero, period);

            ThirdDelay.TrySetResult();
            return System.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, period);
        }
    }

    [Fact]
    public async Task Missing_reader_stops_the_loop_without_publishing_zero()
    {
        await using var provider = new ServiceCollection().BuildServiceProvider();
        using var snapshot = new WorkCenterOperationalMetrics(TimeProvider.System);
        using var worker = CreateWorker(provider, snapshot);

        await worker.StartAsync(CancellationToken.None);
        await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));

        snapshot.IsDue.Should().BeTrue();
    }

    [Fact]
    public async Task A_cancelled_worker_never_creates_a_database_scope()
    {
        var scopes = new Mock<IServiceScopeFactory>(MockBehavior.Strict);
        using var snapshot = new WorkCenterOperationalMetrics(TimeProvider.System);
        using var worker = new WorkCenterMetricsHostedService(
            scopes.Object, snapshot, TimeProvider.System, NullLogger<WorkCenterMetricsHostedService>.Instance);

        await worker.StartAsync(new CancellationToken(canceled: true));
        var execution = worker.ExecuteTask!;
        await FluentActions.Awaiting(() => execution.WaitAsync(TimeSpan.FromSeconds(5)))
            .Should().ThrowAsync<OperationCanceledException>();

        scopes.VerifyNoOtherCalls();
        snapshot.IsDue.Should().BeTrue();
    }

    [Fact]
    public async Task Shutdown_cancels_an_in_flight_read()
    {
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new Mock<IWorkCenterOperationalHealthReader>();
        reader.Setup(service => service.ReadAsync(It.IsAny<CancellationToken>())).Returns(async (CancellationToken ct) =>
        {
            reading.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            throw new InvalidOperationException("Unexpected read completion.");
        });

        var services = new ServiceCollection();
        services.AddSingleton(reader.Object);
        await using var provider = services.BuildServiceProvider();
        using var snapshot = new WorkCenterOperationalMetrics(TimeProvider.System);
        using var worker = CreateWorker(provider, snapshot);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await worker.StartAsync(timeout.Token);
        await reading.Task.WaitAsync(timeout.Token);
        await worker.StopAsync(timeout.Token);
        await worker.ExecuteTask!;

        snapshot.IsDue.Should().BeTrue();
    }

    private static BackgroundService CreateWorker(IServiceProvider provider, WorkCenterOperationalMetrics metrics)
        => new WorkCenterMetricsHostedService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            metrics,
            TimeProvider.System,
            NullLogger<WorkCenterMetricsHostedService>.Instance);
}
