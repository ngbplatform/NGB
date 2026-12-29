using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NGB.Communications.Delivery;
using NGB.Communications.Providers;
using NGB.Persistence.Communications;
using NGB.Runtime.Communications;
using Xunit;

namespace NGB.PropertyManagement.Api.IntegrationTests.Communications;

public sealed partial class WorkerDeliveryTests
{
    [Theory]
    [InlineData(1, false, DeliveryStatus.Accepted)]
    [InlineData(3, false, DeliveryStatus.Accepted)]
    [InlineData(4, false, DeliveryStatus.Unknown)]
    [InlineData(4, true, DeliveryStatus.Unknown)]
    public async Task No_second_handoff_when_finalization_rolls_back(int failures, bool afterWrite, DeliveryStatus terminal)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        var sender = new Sender { Configured = true };
        var fault = new Fault(failures, afterWrite);
        using var first = Worker(sender, configureServices: services =>
        {
            var original = services.Single(x => x.ServiceType == typeof(IDeliveryRepository)).ImplementationType!;
            services.AddScoped<IDeliveryRepository>(sp =>
                new FailingFinalization((IDeliveryRepository)ActivatorUtilities.CreateInstance(sp, original), fault));
        });
        await using var scope = first.Services.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<CommunicationQueue>();
        var history = scope.ServiceProvider.GetRequiredService<ICommunicationHistoryRepository>();
        var query = new HistoryQuery(new HistoryScope("system", null, true, false, false, [], []),
            new(), null, null, null, null, null);

        var content = new CommunicationContent("notice", "notice", "1", "Notice", "Text", "<p>Text</p>");
        var target = new CommunicationTarget(RecipientKind.User, Guid.CreateVersion7(), "Driver",
            "finalize@example.test", null, content);
        await queue.EnqueueAsync(new CommunicationCommand(CommunicationSource.WorkCenter, "notice", "system",
            "finalize", NotificationDeliveryChannel.Email, [target]), ct);
        await first.StartAsync(ct);
        await fault.Reached.Task.WaitAsync(ct);
        await first.StopAsync(ct);
        sender.Messages.Should().ContainSingle();

        var pending = (await history.SearchAsync(query, ct)).Should().ContainSingle().Which;
        pending.Status.Should().Be((short)(failures < 4 ? DeliveryStatus.Accepted : DeliveryStatus.Processing));
        fault.Attempts.Should().Be(Math.Min(4, failures + 1));

        using var replacement = Worker(sender, configureServices: services =>
            services.AddSingleton<TimeProvider>(new FutureTime(DateTime.UtcNow.AddHours(1))));
        await replacement.StartAsync(ct);
        while ((await history.SearchAsync(query, ct)).Any(x => x.Status < (short)DeliveryStatus.Accepted))
            await Task.Delay(20, ct);

        await replacement.StopAsync(ct);
        var final = (await history.SearchAsync(query, ct)).Should().ContainSingle().Which;
        final.Status.Should().Be((short)terminal);
        final.Attempts.Should().Be(1);
        sender.Messages.Should().ContainSingle();
    }

    private sealed class Fault(int failures, bool afterWrite)
    {
        public int Attempts;
        public int Failures => failures;
        public bool AfterWrite => afterWrite;
        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class FailingFinalization(IDeliveryRepository inner, Fault failure) : IDeliveryRepository
    {
        public Task<IReadOnlyList<DeliveryClaim>> ClaimAsync(CommunicationProvider provider,
            string consumer, int count, DateTime now, CancellationToken ct)
            => inner.ClaimAsync(provider, consumer, count, now, ct);

        public Task<bool> BeginTransmissionAsync(DeliveryClaim claim, string consumer, DateTime now, CancellationToken ct)
            => inner.BeginTransmissionAsync(claim, consumer, now, ct);

        public async Task<bool> FinishAsync(DeliveryClaim claim, string consumer, DeliveryResult result,
            DateTime now, CancellationToken ct)
        {
            var number = Interlocked.Increment(ref failure.Attempts);
            if (number <= failure.Failures)
            {
                if (failure.AfterWrite)
                    await inner.FinishAsync(claim, consumer, result, now, ct);

                if (number == 4)
                    failure.Reached.TrySetResult();

                throw new IOException("Injected finalization failure");
            }

            var saved = await inner.FinishAsync(claim, consumer, result, now, ct);
            failure.Reached.TrySetResult();
            return saved;
        }
    }
}
