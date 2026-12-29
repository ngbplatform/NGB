using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NGB.Communications.Storage;
using NGB.Contracts.BusinessObjects;
using NGB.Persistence.Communications;
using NGB.Persistence.UnitOfWork;
using NGB.PropertyManagement;
using NGB.Runtime.UnitOfWork;

namespace NGB.Performance.Communications;

internal sealed class Recovery(string directory, IServiceProvider services)
{
    public const int CleanupFiles = 25;

    private readonly Dictionary<string, DateTime> _recovering = [];
    private readonly Dictionary<string, double> _duration = [];

    public void Begin(string outage) => _recovering.Add(outage, DateTime.UtcNow);

    public async Task CheckAsync(CancellationToken ct)
    {
        if (_recovering.Count == 0)
            return;

        await using var scope = services.CreateAsyncScope();
        var history = scope.ServiceProvider.GetRequiredService<ICommunicationHistoryRepository>();
        foreach (var (outage, restored) in _recovering.ToArray())
        {
            var query = new HistoryQuery(new HistoryScope("system", null, true, true, true, [], []),
                new(UntilUtc: restored), null, null, null, null, null);
            var pending = false;
            foreach (var status in new[] { DeliveryStatus.Queued, DeliveryStatus.Processing, DeliveryStatus.RetryScheduled })
            {
                if ((await history.SearchAsync(query with { Status = (short)status }, ct)).Count == 0)
                    continue;

                pending = true;
                break;
            }

            if (pending)
                continue;

            _duration.Add(outage, (DateTime.UtcNow - restored).TotalSeconds);
            _recovering.Remove(outage);
            await File.WriteAllTextAsync(Path.Combine(directory, "recovery-seconds.json"), JsonSerializer.Serialize(_duration), ct);
        }
    }

    public void Verify()
    {
        if (_duration.Count != 2 || _duration.Values.Any(seconds => seconds > 240))
            throw new InvalidOperationException("Pre-recovery deliveries did not drain within four minutes.");
    }

    public static async Task SeedCleanupAsync(IServiceProvider services, Guid lease, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<ICommunicationSnapshotStorage>();
        var records = scope.ServiceProvider.GetRequiredService<ICommunicationHistoryRepository>();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var target = new BusinessObjectRef(BusinessObjectKind.Document, PropertyManagementCodes.Lease, lease);
        var created = DateTime.UtcNow.AddDays(-2);
        var bytes = new byte[16384];
        var version = Convert.ToHexStringLower(SHA256.HashData(bytes));
        for (var i = 0; i < CleanupFiles; i++)
        {
            var id = Guid.CreateVersion7();
            var file = new CommunicationBinding(id, null, id, $"snapshots/{id:N}", "abandoned.bin",
                "application/octet-stream", bytes.Length, "{}", version);
            using var stream = new MemoryStream(bytes, writable: false);
            await storage.WriteAsync(file.StorageKey, stream, stream.Length, ct);
            await uow.ExecuteInUowTransactionAsync(async token =>
            {
                await records.RegisterAsync(file, target, "system", created, token);
                await records.MarkReadyAsync(id, created, token);
            }, ct);
        }
    }
}
