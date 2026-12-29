using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using NGB.Communications.Delivery;
using NGB.Communications.Providers;
using NGB.Communications.Storage;
using NGB.Contracts.BusinessObjects;
using NGB.Persistence.Communications;
using NGB.PropertyManagement;
using NGB.PropertyManagement.Api.IntegrationTests.Infrastructure;
using NGB.Runtime.Communications;
using NGB.Testing.Minio;

namespace NGB.Performance.Communications;

internal static class DeliveryMatrix
{
    private sealed record Scenario(string Name, int Workers, int Count, int Delay = 0, int Rate = 0, int Files = 0, int Bytes = 0);

    private static readonly Scenario[] Cases =
    [
        new("warmup", 1, 20),
        new("single-fast", 1, 400),
        new("dual-fast", 2, 400),
        new("single-slow", 1, 400, Delay: 250),
        new("dual-slow", 2, 400, Delay: 250),
        new("limited", 1, 32, Rate: 24),
        new("small-files", 1, 80, Files: 5, Bytes: 16384),
        new("large-short", 1, 8, Files: 1, Bytes: 15 * 1024 * 1024),
        new("large-long", 1, 40, Files: 1, Bytes: 15 * 1024 * 1024)
    ];

    public static async Task ExecuteAsync(
        string directory,
        PmIntegrationFixture fixture,
        CommunicationProvider provider,
        MinioIntegrationFixture storage,
        Guid lease,
        CancellationToken ct)
    {
        var target = new BusinessObjectRef(BusinessObjectKind.Document, PropertyManagementCodes.Lease, lease);
        foreach (var test in Cases)
        {
            await using var run = new DeliveryRun(Path.Combine(directory, test.Name), fixture, provider, storage,
                test.Workers, test.Delay, test.Rate);
            await EnqueueAsync(run.Services, test, target, ct);
            await run.SampleAsync("seeded", ct);
            await run.StartAsync(ct);
            await run.VerifyAsync(test.Count, test.Count * test.Files, test.Name, ct);
        }
    }

    private static async Task EnqueueAsync(IServiceProvider services, Scenario test, BusinessObjectRef target, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<CommunicationQueue>();
        var storage = scope.ServiceProvider.GetRequiredService<ICommunicationSnapshotStorage>();
        var records = scope.ServiceProvider.GetRequiredService<ICommunicationHistoryRepository>();
        var files = new List<CommunicationBinding>();
        for (var i = 0; i < test.Files; i++)
        {
            var id = Guid.CreateVersion7();
            var bytes = new byte[test.Bytes];
            new Random(i).NextBytes(bytes);
            var file = new CommunicationBinding(id, null, id, $"snapshots/{id:N}",
                $"fixture-{i}.bin", "application/octet-stream", bytes.Length, "{}", Convert.ToHexStringLower(SHA256.HashData(bytes)));
            using var stream = new MemoryStream(bytes, writable: false);
            await storage.WriteAsync(file.StorageKey, stream, stream.Length, ct);
            files.Add(file);
        }

        var content = new CommunicationContent("test", "test", "1", test.Name, "Test", "<p>Test</p>");
        var recipients = Enumerable.Range(0, test.Count).Select(i => new CommunicationTarget(
            RecipientKind.User, Guid.NewGuid(), i.ToString(), $"recipient{i}@example.org", null, content)).ToArray();
        var command = new CommunicationCommand(CommunicationSource.BusinessObject, "test", "system", test.Name,
            NotificationDeliveryChannel.Email, recipients, Object: target, Version: 1);
        await queue.EnqueueAsync(command, ct, async (operation, messages, token) =>
        {
            foreach (var file in files)
            {
                await records.RegisterAsync(file, target, "system", DateTime.UtcNow, token);
                await records.MarkReadyAsync(file.Id, DateTime.UtcNow, token);
            }

            await records.BindAsync(operation, messages.Select(message => message.Id).ToArray(), files, token);
        });
    }
}
