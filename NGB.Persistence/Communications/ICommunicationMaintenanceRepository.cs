namespace NGB.Persistence.Communications;

public sealed record SnapshotDeletion(Guid Id, string StorageKey, bool DeleteObject);

public interface ICommunicationMaintenanceRepository
{
    Task<int> PruneAsync(DateTime cutoff, DateTime now, int count, CancellationToken ct);

    Task<IReadOnlyList<SnapshotDeletion>> ClaimFilesAsync(
        DateTime cutoff,
        DateTime now,
        int count,
        CancellationToken ct);

    Task ConfirmAsync(IReadOnlyList<Guid> ids, CancellationToken ct);
}
