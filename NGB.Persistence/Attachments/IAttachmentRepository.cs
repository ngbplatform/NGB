using NGB.Attachments;
using NGB.Contracts.BusinessObjects;

namespace NGB.Persistence.Attachments;

public interface IAttachmentRepository
{
    Task LockTargetAsync(BusinessObjectRef target, CancellationToken ct);
    Task<long> CountReservedAsync(BusinessObjectRef target, CancellationToken ct);
    Task<AttachmentRecord?> GetAsync(Guid id, bool forUpdate, CancellationToken ct);

    /// <summary>Reads the requested rows of one object. Locking reads require an active transaction.</summary>
    async Task<IReadOnlyDictionary<Guid, AttachmentRecord>> GetByIdsAsync(
        BusinessObjectRef target,
        IReadOnlyCollection<Guid> ids,
        bool forUpdate,
        CancellationToken ct)
    {
        // Compatibility for adapters that only implement single-row reads.
        var result = new Dictionary<Guid, AttachmentRecord>();
        foreach (var id in ids.Distinct().Order())
        {
            var row = await GetAsync(id, forUpdate, ct);
            if (row is not null && row.Target == target)
                result.Add(row.Id, row);
        }

        return result;
    }

    Task<IReadOnlyList<AttachmentRecord>> ListAsync(
        BusinessObjectRef target,
        int take,
        Guid? cursor,
        CancellationToken ct);

    Task InsertAsync(AttachmentRecord record, CancellationToken ct);
    Task SaveAsync(AttachmentRecord record, CancellationToken ct);
    Task<IReadOnlyList<AttachmentRecord>> LockStalePendingAsync(DateTime beforeUtc, int take, CancellationToken ct);
}

public interface IBusinessObjectContentSummaryReader
{
    Task<BusinessObjectContentSummary> GetAsync(
        BusinessObjectRef target,
        bool attachments,
        bool notes,
        CancellationToken ct);
}
