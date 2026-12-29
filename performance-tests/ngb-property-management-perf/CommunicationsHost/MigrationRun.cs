using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NGB.Persistence.Outbox;
using NGB.Persistence.UnitOfWork;
using NGB.PostgreSql.Bootstrap;
using NGB.PropertyManagement.Api.IntegrationTests.Communications;
using NGB.Runtime.UnitOfWork;

namespace NGB.Performance.Communications;

internal static class MigrationRun
{
    public static async Task ExecuteAsync(string directory, DatabaseMetrics metrics, CancellationToken ct)
    {
        const int seed = 100000;
        var fixture = new UpgradeFixture(metrics);
        try
        {
            await fixture.InitializeAsync();
            await using var services = fixture.CreateServices();
            for (var i = 0; i < seed; i += 500)
                await AppendAsync(500);

            await Timings.RunControlAsync(directory, "legacy-write", () => AppendAsync(1));
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var active = 0;
            var written = 0;
            var writers = Enumerable.Range(0, 2).Select(WriteAsync).ToArray();
            var watch = new Stopwatch();
            try
            {
                await Task.WhenAny(ready.Task, writers[0], writers[1]).WaitAsync(ct);
                if (!ready.Task.IsCompleted)
                    throw new InvalidOperationException("Legacy writer stopped before migration.");

                watch.Start();
                await Task.Run(() => DatabaseBootstrapper.InitializeAsync(fixture.ConnectionString, ct), ct);
                watch.Stop();
            }
            finally
            {
                done.TrySetResult();
                await Task.WhenAll(writers);
            }

            await using var scope = services.CreateAsyncScope();
            var repository = scope.ServiceProvider.GetRequiredService<IOutboxEventRepository>();
            var state = await repository.GetHealthAsync(CommunicationUpgradeFixture.Consumer, ct);
            var expected = seed + 103 + written;
            var report = new { seed, written, expected, state.PendingCount, state.FailedCount, migrationMs = watch.Elapsed.TotalMilliseconds };
            await File.WriteAllTextAsync(Path.Combine(directory, "upgrade.json"), JsonSerializer.Serialize(report), ct);
            await metrics.SaveAsync(directory, ct);
            if (state.PendingCount != expected || state.FailedCount != 0 || written < 4)
                throw new InvalidOperationException("Legacy outbox counts do not match committed writes.");

            async Task AppendAsync(int count)
            {
                await using var batch = services.CreateAsyncScope();
                var uow = batch.ServiceProvider.GetRequiredService<IUnitOfWork>();
                await uow.ExecuteInUowTransactionAsync(token =>
                    CommunicationUpgradeFixture.AppendAsync(batch.ServiceProvider, count, token), ct);
            }

            async Task WriteAsync(int index)
            {
                var timings = new Timings();
                await AppendAsync(1);
                Interlocked.Increment(ref written);
                if (Interlocked.Increment(ref active) == 2)
                    ready.TrySetResult();

                do
                {
                    await timings.MeasureAsync(() => AppendAsync(1));
                    Interlocked.Increment(ref written);
                } while (!done.Task.IsCompleted);

                if (timings.Save(directory, $"legacy-writer-{index}") > 2000)
                    throw new InvalidOperationException("Legacy write p95 exceeded 2 seconds during migration.");
            }
        }
        finally
        {
            await fixture.DisposeAsync();
        }
    }
}
