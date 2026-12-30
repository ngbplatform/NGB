using NGB.Communications.Delivery;
using NGB.Contracts.Communications;
using NGB.Contracts.Metadata;
using NGB.Metadata.Catalogs.Storage;
using NGB.Metadata.Documents.Storage;
using NGB.Persistence.Communications;
using NGB.Tools.Extensions;

namespace NGB.Runtime.Communications;

internal sealed class CommunicationHistoryOptions(
    IDocumentTypeRegistry? documents = null,
    ICatalogTypeRegistry? catalogs = null)
{
    private static readonly IReadOnlyList<MetadataOptionDto> Channels 
        = Options(Enum.GetValues<NotificationDeliveryChannel>().Where(channel => channel != NotificationDeliveryChannel.InApp));

    private static readonly IReadOnlyList<MetadataOptionDto> Statuses = Options(Enum.GetValues<DeliveryStatus>());
    private static readonly IReadOnlyList<MetadataOptionDto> Sources = Options(Enum.GetValues<CommunicationSource>());

    private readonly MetadataOptionDto[] _documents = (documents?.GetAll() ?? [])
        .Where(x => IsLabel(x.Presentation?.DisplayName, x.TypeCode))
        .Select(x => new MetadataOptionDto(x.TypeCode, x.Presentation!.DisplayName!))
        .ToArray();

    private readonly MetadataOptionDto[] _catalogs = (catalogs?.All() ?? [])
        .Where(x => IsLabel(x.DisplayName, x.CatalogCode))
        .Select(x => new MetadataOptionDto(x.CatalogCode, x.DisplayName))
        .ToArray();

    public CommunicationHistoryOptionsDto For(HistoryScope scope)
    {
        var recordTypes = VisibleTypes(_documents, scope.Documents, scope.AllTypes)
            .Concat(VisibleTypes(_catalogs, scope.Catalogs, scope.AllTypes))
            .DistinctBy(x => x.Value)
            .OrderBy(x => x.Label, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new CommunicationHistoryOptionsDto(Channels, Statuses, Sources, recordTypes);
    }

    private static IEnumerable<MetadataOptionDto> VisibleTypes(
        MetadataOptionDto[] types,
        string[] allowed,
        bool allTypes)
    {
        if (allTypes)
            return types;

        var codes = allowed.ToHashSet(StringComparer.Ordinal);

        return types.Where(x => codes.Contains(x.Value));
    }

    private static bool IsLabel(string? label, string code) => !string.IsNullOrWhiteSpace(label) && label != code;

    private static IReadOnlyList<MetadataOptionDto> Options<T>(IEnumerable<T> values)
        where T : struct, Enum
        => values.Select(value => new MetadataOptionDto(value.ToCode(), value.ToDisplay()))
            .ToList()
            .AsReadOnly();
}
