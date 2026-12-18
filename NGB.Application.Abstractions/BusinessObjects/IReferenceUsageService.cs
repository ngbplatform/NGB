using NGB.Contracts.BusinessObjects;

namespace NGB.Application.Abstractions.BusinessObjects;

public interface IReferenceUsageService
{
    Task<ReferenceUsagePage> GetAsync(
        BusinessObjectRef target,
        string? search,
        int limit,
        string? cursor,
        CancellationToken ct);
}
