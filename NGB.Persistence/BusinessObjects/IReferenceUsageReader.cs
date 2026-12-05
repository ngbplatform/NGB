using NGB.Contracts.BusinessObjects;

namespace NGB.Persistence.BusinessObjects;

public sealed record ReferenceUsageField(string Table, string Column, string Label, string? MirroredRelationship);

public sealed record ReferenceUsageSource(
    BusinessObjectKind Kind,
    string TypeCode,
    string Label,
    string HeadTable,
    string? DisplayColumn,
    IReadOnlyList<ReferenceUsageField> Fields,
    IReadOnlyDictionary<string, string> Relationships);

public interface IReferenceUsageReader
{
    Task<ReferenceUsagePage> ReadAsync(
        Guid targetId,
        IReadOnlyList<ReferenceUsageSource> sources,
        BusinessObjectRef? after,
        string? search,
        int limit,
        CancellationToken ct);
}
