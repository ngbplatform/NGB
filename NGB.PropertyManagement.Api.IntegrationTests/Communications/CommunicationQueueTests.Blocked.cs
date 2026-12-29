using System.Diagnostics;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NGB.Communications.Providers;
using NGB.Persistence.Communications;
using NGB.Persistence.UnitOfWork;
using NGB.PropertyManagement.Api.IntegrationTests.Infrastructure;
using NGB.Runtime.Communications;
using NGB.Runtime.UnitOfWork;
using Xunit;

namespace NGB.PropertyManagement.Api.IntegrationTests.Communications;

public sealed partial class CommunicationQueueTests
{
    [Fact]
    public async Task Blocked_prefix_can_be_skipped_without_mutation_and_reclaimed_by_the_original_sender()
    {
        await using var factory = new PmApiFactory(fixture);
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var uow = services.GetRequiredService<IUnitOfWork>();
        var repository = services.GetRequiredService<IDeliveryRepository>();
        var reader = services.GetRequiredService<ICommunicationHealthReader>();
        var original = Provider with { SenderKey = "original@example.test" };
        var oldQueue = ActivatorUtilities.CreateInstance<CommunicationQueue>(services,
            new CommunicationProviders([original]), TimeProvider.System);
        var current = Queue(services);
        var total = 0;

        foreach (var target in new[] { 0, 2000, 10000, 100000 })
        {
            while (total < target)
            {
                await oldQueue.EnqueueAsync(Request(2000), default);
                total += 2000;
            }

            var idle = new List<double>();
            var active = new List<double>();
            for (var i = 0; i < 21; i++)
            {
                var timer = Stopwatch.StartNew();
                var empty = await ClaimAsync(Provider);
                idle.Add(timer.Elapsed.TotalMilliseconds);
                empty.Should().BeEmpty();

                var receipt = await current.EnqueueAsync(Request(20), default);
                timer.Restart();
                var batch = await ClaimAsync(Provider);
                active.Add(timer.Elapsed.TotalMilliseconds);
                batch.Select(x => x.Id!.Value).Should().BeEquivalentTo(receipt.DeliveryIds);
                batch.Should().OnlyContain(x => x.AttemptCount == 0 && !x.TransmissionStarted);
            }

            var health = (await reader.ReadAsync([Provider], DateTime.UtcNow, default)).Single();
            health.Blocked.Should().Be(target);
            output.WriteLine($"BLOCKED {total} idle {Summarize(idle)} active {Summarize(active)}");
        }

        var restored = await ClaimAsync(original);
        restored.Should().HaveCount(20).And.OnlyContain(row => row.AttemptCount == 0 && row.ClaimNumber == 1);
        var matching = new List<double>();
        for (var i = 0; i < 21; i++)
        {
            var timer = Stopwatch.StartNew();
            var batch = await ClaimAsync(original);
            matching.Add(timer.Elapsed.TotalMilliseconds);
            batch.Should().HaveCount(20).And.OnlyContain(row => row.AttemptCount == 0 && row.ClaimNumber == 1);
        }

        output.WriteLine($"RESTORED {total} active {Summarize(matching)}");

        Task<IReadOnlyList<DeliveryClaim>> ClaimAsync(CommunicationProvider provider)
            => uow.ExecuteInUowTransactionAsync(ct => repository.ClaimAsync(provider, Consumer, 20, DateTime.UtcNow, ct));

        static string Summarize(List<double> samples)
        {
            var sorted = samples.Skip(1).Order().ToArray();
            return $"p50={sorted[9]:F2} p95={sorted[18]:F2} max={sorted[19]:F2}";
        }
    }
}
