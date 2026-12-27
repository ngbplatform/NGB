using NGB.Application.Abstractions.BusinessObjects;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Common;
using NGB.Core.Security;
using NGB.Persistence.BusinessObjects;
using NGB.Runtime.Security;
using NGB.Tools.Diagnostics;
using NGB.Tools.Exceptions;
using NGB.Tools.Paging;

namespace NGB.Runtime.BusinessObjects;

internal sealed class ReferenceUsageService(
    IBusinessObjectResolver resolver,
    INgbAccessChecker access,
    ReferenceUsageIndex index,
    IReferenceUsageReader reader)
    : IReferenceUsageService
{
    public Task<ReferenceUsagePage> GetAsync(
        BusinessObjectRef target,
        string? search,
        int limit,
        string? cursor,
        CancellationToken ct)
        => NgbTrace.MeasureAsync(
            DiagnosticOperations.WhereUsedGet,
            (Service: this, target, search, limit, cursor),
            static (state, token) => state.Service.GetCoreAsync(
                state.target,
                state.search,
                state.limit,
                state.cursor,
                token),
            ct);

    private async Task<ReferenceUsagePage> GetCoreAsync(
        BusinessObjectRef target,
        string? search,
        int limit,
        string? cursor,
        CancellationToken ct)
    {
        if (limit is < ReferenceUsageLimits.MinPageSize or > ReferenceUsageLimits.MaxPageSize
            || search?.Length > InputTextLimits.MaxSearchLength
            || cursor?.Length > ReferenceUsageLimits.MaxCursorLength)
        {
            throw new NgbArgumentInvalidException("query", "Invalid reference search or page limits.");
        }

        if (!Enum.IsDefined(target.Kind) || !BusinessObjectResolver.HasIdAndTypeCode(target))
            throw new NgbArgumentInvalidException("target", "A valid business object identity is required.");

        await access.RequireAsync(Resource(target.Kind), target.TypeCode, NgbPermissionActions.ViewWhereUsed, ct);
        await resolver.ResolveAsync(target, ct);
        var snapshot = await access.GetSnapshotAsync(ct);
        var sources = index
            .Get(target)
            .Where(source => snapshot.Has(Resource(source.Kind), source.TypeCode, NgbPermissionActions.View))
            .ToArray();

        search = InputTextLimits.NormalizeSearch(search);

        var scope = OpaqueCursorCodec.BuildKind(
            "where-used",
            target.Kind.ToString(),
            target.TypeCode,
            target.Id.ToString("N"),
            search,
            snapshot.AccessCacheKey);

        BusinessObjectRef? after = cursor is null
            ? null
            : OpaqueCursorCodec.Decode<BusinessObjectRef>(scope, cursor);

        if (after is { } position
            && (position.Id == Guid.Empty
                || !sources.Any(s => s.Kind == position.Kind && s.TypeCode == position.TypeCode)))
        {
            throw new NgbArgumentInvalidException("cursor", "Cursor is invalid for this query.");
        }

        var page = await reader.ReadAsync(target.Id, sources, after, search, limit + 1, ct);
        if (page.Items.Count <= limit)
            return page;

        return page with
        {
            Items = page.Items.Take(limit).ToArray(),
            NextCursor = OpaqueCursorCodec.Encode(scope, page.Items[limit - 1].Source)
        };
    }

    private static string Resource(BusinessObjectKind kind)
        => kind == BusinessObjectKind.CatalogItem ? NgbResourceKinds.Catalog : NgbResourceKinds.Document;
}
