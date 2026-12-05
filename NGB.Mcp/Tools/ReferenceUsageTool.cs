using System.ComponentModel.DataAnnotations;
using NGB.Application.Abstractions.BusinessObjects;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Common;

namespace NGB.Mcp.Tools;

public sealed record ReferenceUsageRequest(
    BusinessObjectRef Target,
    [property: StringLength(InputTextLimits.MaxSearchLength)] string? Search = null,
    [property: Range(ReferenceUsageLimits.MinPageSize, ReferenceUsageLimits.MaxPageSize)] int Limit = ReferenceUsageLimits.DefaultPageSize,
    [property: StringLength(ReferenceUsageLimits.MaxCursorLength)] string? Cursor = null);

internal sealed class ReferenceUsageTool(IReferenceUsageService service, IMcpNgbLinkResolver links)
    : IMcpReadToolHandler<ReferenceUsageRequest, ReferenceUsagePage>, IMcpReadSourceProvider<ReferenceUsageRequest, ReferenceUsagePage>
{
    public ValueTask<IReadOnlyList<McpReadSource>> GetSourcesAsync(
        ReferenceUsageRequest request,
        ReferenceUsagePage result,
        CancellationToken ct)
    {
        var sources = result.Items
            .Select(item =>
            {
                var kind = item.Source.Kind == BusinessObjectKind.CatalogItem ? McpSourceKind.Catalog : McpSourceKind.Document;
                var source = ReadValidation.Source(kind, item.Source.TypeCode, item.Source.Id, links);
                return new McpReadSource(source.Kind, source.TypeCode, source.Id, item.Display, source.OpenInNgb);
            })
            .ToArray();

        return ValueTask.FromResult<IReadOnlyList<McpReadSource>>(sources);
    }

    public Task<ReferenceUsagePage> ExecuteAsync(ReferenceUsageRequest request, CancellationToken ct)
        => service.GetAsync(request.Target, request.Search, request.Limit, request.Cursor, ct);
}
