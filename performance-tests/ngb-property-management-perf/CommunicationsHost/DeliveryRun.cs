using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NGB.Attachments.MinIO;
using NGB.Communications.Providers;
using NGB.Persistence.Communications;
using NGB.Persistence.Outbox;
using NGB.PropertyManagement.Api.IntegrationTests.Communications;
using NGB.PropertyManagement.Api.IntegrationTests.Infrastructure;
using NGB.Testing.Communications;
using NGB.Testing.Minio;

namespace NGB.Performance.Communications;

internal sealed class DeliveryRun : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, string> _accepted = new(StringComparer.Ordinal);
    private readonly List<IHost> _workers = [];
    private readonly string _directory;
    private readonly int _rate;
    private readonly Stopwatch _elapsed = new();
    private readonly ResourceMonitor _monitor;
    private int _duplicates;

    public DeliveryRun(
        string directory,
        PmIntegrationFixture fixture,
        CommunicationProvider provider,
        MinioIntegrationFixture storage,
        int workers,
        int delay = 0,
        int rate = 0)
    {
        _directory = Directory.CreateDirectory(directory).FullName;
        _rate = rate;
        _monitor = new ResourceMonitor(directory, rate);
        Relay = new MinioTestEndpoint(storage);
        Smtp = new CommunicationSmtpFixture(capture: false)
        {
            LatencyMilliseconds = delay,
            OnAccepted = (id, address) =>
            {
                if (!_accepted.TryAdd(id, address))
                    Interlocked.Increment(ref _duplicates);
            }
        };
        for (var i = 0; i < workers; i++)
        {
            _workers.Add(CommunicationWorkerHost.Create(fixture.ConnectionString, provider, Smtp, services =>
            {
                services.AddNgbMinioCommunications(options =>
                {
                    options.InternalEndpoint = Relay.Endpoint;
                    options.AccessKey = storage.AccessKey;
                    options.SecretKey = storage.SecretKey;
                    options.Bucket = storage.Bucket;
                    options.AllowInsecureHttp = true;
                }, "ngb-communications");
            }, rate));
        }
    }

    public int CleanupCount => _monitor.CleanupCount;
    public IServiceProvider Services => _workers[0].Services;
    public CommunicationSmtpFixture Smtp { get; }
    public MinioTestEndpoint Relay { get; }

    public async Task StartAsync(CancellationToken ct)
    {
        _elapsed.Start();
        await Task.WhenAll(_workers.Select(worker => worker.StartAsync(ct)));
    }

    public Task<long> SampleAsync(string phase, CancellationToken ct)
        => _monitor.SampleAsync(Services, Smtp, phase, ct);

    public async Task VerifyAsync(int expected, int expectedFiles, string? subject, CancellationToken ct)
    {
        var drain = Stopwatch.StartNew();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMinutes(5));
        while (await SampleAsync("drain", deadline.Token) > 0)
        {
            await Task.Delay(expectedFiles > 0 && subject is not null ? 100 : 500, deadline.Token);
        }

        _elapsed.Stop();
        drain.Stop();
        await using var scope = Services.CreateAsyncScope();
        var history = scope.ServiceProvider.GetRequiredService<ICommunicationHistoryRepository>();
        var outbox = scope.ServiceProvider.GetRequiredService<IOutboxEventRepository>();
        var final = await outbox.GetHealthAsync("communications.email", ct);
        var query = new HistoryQuery(new HistoryScope("system", null, true, true, true, [], []),
            new(Search: subject), null, null, null, null, null);
        var found = 0;
        var files = 0;
        var attempts = 0;
        while (true)
        {
            var rows = await history.SearchAsync(query, ct);
            foreach (var row in rows.Take(50))
            {
                var messageId = $"{row.Id:N}@{row.Sender.Split('@')[^1]}";
                if (row.Status != (short)DeliveryStatus.Accepted || row.Body is not null || row.Html is not null
                    || !_accepted.TryRemove(messageId, out var address) || address != row.Address)
                    throw new InvalidOperationException("History and SMTP disagree on the delivery or its envelope.");

                found++;
                attempts += row.Attempts;
                files += row.Attachments;
            }

            if (rows.Count <= 50)
                break;

            query = query with { AfterUtc = rows[49].CreatedAtUtc, AfterId = rows[49].Id };
        }

        var summary = new
        {
            expected, found, files, attempts, CleanupCount,
            workers = _workers.Count,
            ratePerMinute = _rate,
            elapsedSeconds = _elapsed.Elapsed.TotalSeconds,
            drainSeconds = drain.Elapsed.TotalSeconds,
            messagesPerSecond = found / _elapsed.Elapsed.TotalSeconds,
            _monitor.PeakActive, _monitor.PeakBacklog, _monitor.OldestSeconds, _monitor.Commands,
            _monitor.PeakStartsPerMinute, _monitor.PeakTempBytes, _monitor.CurrentTempBytes,
            Smtp.Accepted, Smtp.Rejected, Smtp.Connections,
            duplicates = _duplicates,
            final.PendingCount, final.FailedCount
        };
        var json = JsonSerializer.Serialize(summary);
        await File.WriteAllTextAsync(Path.Combine(_directory, "delivery.json"), json, ct);
        Console.WriteLine(json);
        if (expected <= 0 || found != expected || Smtp.Accepted != expected || files != expectedFiles
            || _duplicates != 0 || !_accepted.IsEmpty || final.PendingCount != 0 || final.FailedCount != 0
            || _monitor.PeakActive < 1 || _monitor.PeakActive > 4 * _workers.Count
            || _monitor.Commands == 0 || _monitor.CurrentTempBytes > 1024 * 1024
            || (subject is not null && _monitor.PeakTempBytes > 4L * _workers.Count * 15 * 1024 * 1024 + 1024 * 1024)
            || (_rate > 0 && (_monitor.PeakStartsPerMinute > _rate || _elapsed.Elapsed < TimeSpan.FromSeconds(59))))
            throw new InvalidOperationException("Delivery reconciliation, concurrency or rate limit check failed.");
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            if (_elapsed.IsRunning || _elapsed.Elapsed > TimeSpan.Zero)
                await Task.WhenAll(_workers.Select(worker => worker.StopAsync(timeout.Token)));
        }
        finally
        {
            foreach (var worker in _workers)
                worker.Dispose();

            await Smtp.DisposeAsync();
            await Relay.DisposeAsync();
            _monitor.Dispose();
        }
    }
}
