using Hangfire;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NGB.Communications.Storage;
using NGB.Persistence.Communications;
using NGB.Persistence.UnitOfWork;
using NGB.Runtime.UnitOfWork;
using NGB.Tools.Diagnostics;

namespace NGB.BackgroundJobs.Communications;

public sealed class CommunicationMaintenance(
    IServiceScopeFactory scopes,
    TimeProvider clock,
    ILogger<CommunicationMaintenance> logger,
    CommunicationMaintenanceOptions? options = null,
    ICommunicationSnapshotStorage? storage = null)
{
    internal const string JobId = "communications.maintenance";
    private const int LockTimeoutSeconds = 1;

    [DisableConcurrentExecution(LockTimeoutSeconds)]
    [AutomaticRetry(Attempts = 0)]
    public async Task RunAsync(CancellationToken ct)
    {
        if (options is not { Enabled: true })
            return;

        using var measure = CommunicationDiagnostics.Measure("maintenance");
        var now = clock.GetUtcNow().UtcDateTime;
        for (var batch = 0; options.RetentionDays > 0 && batch < options.BatchesPerRun; batch++)
        {
            var count = await ExecuteAsync((repository, token) =>
                repository.PruneAsync(now.AddDays(-options.RetentionDays), now, options.BatchSize, token), ct);

            RecordCleanup(count, "pruned");

            if (count < options.BatchSize)
                break;
        }

        for (var batch = 0; storage is not null && batch < options.BatchesPerRun; batch++)
        {
            var candidates = await ExecuteAsync((repository, token) =>
                repository.ClaimFilesAsync(
                    now.AddHours(-options.TemporaryAgeHours),
                    now,
                    options.BatchSize,
                    token),
                ct);

            var completed = new List<Guid>();

            foreach (var group in candidates.GroupBy(x => x.StorageKey))
            {
                try
                {
                    if (group.All(x => x.DeleteObject))
                        await storage.DeleteAsync(group.Key, ct);

                    completed.AddRange(group.Select(x => x.Id));
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    RecordCleanup(1, DiagnosticOutcomes.Failed);
                    logger.LogWarning("Communication snapshot cleanup deferred");
                }
            }

            if (completed.Count > 0)
            {
                await ExecuteAsync(async (repository, token) =>
                {
                    await repository.ConfirmAsync(completed, token);
                    return completed.Count;
                }, ct);

                RecordCleanup(completed.Count, "removed");
            }

            if (candidates.Count < options.BatchSize)
                break;
        }
    }

    private static void RecordCleanup(int count, string outcome)
        => CommunicationDiagnostics.Cleanup.Add(count, new KeyValuePair<string, object?>(DiagnosticAttributes.Outcome, outcome));

    private async Task<T> ExecuteAsync<T>(
        Func<ICommunicationMaintenanceRepository, CancellationToken, Task<T>> action,
        CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<ICommunicationMaintenanceRepository>();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        return await uow.ExecuteInUowTransactionAsync(token => action(repository, token), ct);
    }
}
