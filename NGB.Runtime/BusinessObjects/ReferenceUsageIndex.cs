using System.Collections.Frozen;
using NGB.Accounting.Documents;
using NGB.Contracts.BusinessObjects;
using NGB.Definitions;
using NGB.Metadata.Base;
using NGB.Persistence.BusinessObjects;

namespace NGB.Runtime.BusinessObjects;

internal sealed class ReferenceUsageIndex
{
    private readonly FrozenDictionary<(BusinessObjectKind Kind, string Code), ReferenceUsageSource[]> _sources;

    public ReferenceUsageIndex(DefinitionsRegistry definitions)
    {
        var incoming = new Dictionary<(BusinessObjectKind, string), List<ReferenceUsageSource>>();
        var documents = definitions.Documents.Select(x => x.Metadata).ToArray();

        foreach (var document in documents)
        {
            var fields = document.Tables
                .SelectMany(table => table.Columns
                .Where(column => column.Type == ColumnType.Guid && (column.ReferenceTarget ?? column.Lookup) is not null)
                .Select(column => ((column.ReferenceTarget ?? column.Lookup)!, new ReferenceUsageField(
                    table.TableName,
                    column.ColumnName,
                    Location(table.PartCode, column.UiLabel, column.ColumnName),
                    column.MirroredRelationship?.RelationshipCode ?? column.EquivalentRelationshipCode))));

            var head = document.Tables.Single(x => x.Kind == TableKind.Head);

            var source = new ReferenceUsageSource(DocumentKind(document.TypeCode), document.TypeCode,
                document.Presentation?.DisplayName ?? document.TypeCode, head.TableName,
                head.Columns.FirstOrDefault(x => x.ColumnName == "display")?.ColumnName, [], FrozenDictionary<string, string>.Empty);

            var byTarget = GroupFields(fields);

            foreach (var target in documents)
            {
                var relationships = definitions.DocumentRelationshipTypes
                    .Where(x => Allows(x.AllowedFromTypeCodes, source.TypeCode) && Allows(x.AllowedToTypeCodes, target.TypeCode))
                    .ToFrozenDictionary(x => x.Code, x => x.Name, StringComparer.OrdinalIgnoreCase);

                var key = (DocumentKind(target.TypeCode), target.TypeCode);
                byTarget.Remove(key, out var locations);
                
                if (relationships.Count > 0 || locations is not null)
                    Add(key, source with { Fields = locations ?? [], Relationships = relationships });
            }

            foreach (var (key, locations) in byTarget)
            {
                Add(key, source with { Fields = locations });
            }
        }

        foreach (var catalog in definitions.Catalogs.Select(x => x.Metadata))
        {
            var fields = catalog.Tables.SelectMany(table => table.Columns
                .Where(column => column is { ColumnType: ColumnType.Guid, Lookup: not null })
                .Select(column => (column.Lookup!, new ReferenceUsageField(
                    table.TableName,
                    column.ColumnName,
                    Location(table.PartCode, column.UiLabel, column.ColumnName),
                    null))));

            foreach (var (key, locations) in GroupFields(fields))
            {
                Add(key, new(
                    BusinessObjectKind.CatalogItem,
                    catalog.CatalogCode,
                    catalog.DisplayName,
                    catalog.Presentation.TableName,
                    catalog.Presentation.DisplayColumn,
                    locations,
                    FrozenDictionary<string, string>.Empty));
            }
        }

        _sources = incoming
            .ToFrozenDictionary(x => x.Key, x => x.Value
                .OrderBy(source => source.Kind)
                .ThenBy(source => source.TypeCode, StringComparer.Ordinal)
                .ToArray());

        void Add((BusinessObjectKind, string) key, ReferenceUsageSource source)
        {
            if (!incoming.TryGetValue(key, out var list))
                incoming.Add(key, list = []);

            list.Add(source);
        }
    }

    public IReadOnlyList<ReferenceUsageSource> Get(BusinessObjectRef target)
        => _sources.GetValueOrDefault((target.Kind, target.TypeCode)) ?? [];

    private static Dictionary<(BusinessObjectKind, string), ReferenceUsageField[]> GroupFields(
        IEnumerable<(LookupSourceMetadata Lookup, ReferenceUsageField Field)> fields)
        => fields.SelectMany(item => Targets(item.Lookup).Select(key => (key, item.Field)))
            .GroupBy(item => item.key)
            .ToDictionary(group => group.Key, group => group.Select(item => item.Field).ToArray());

    private static IEnumerable<(BusinessObjectKind, string)> Targets(LookupSourceMetadata lookup)
        => lookup switch
        {
            CatalogLookupSourceMetadata catalog => [(BusinessObjectKind.CatalogItem, catalog.CatalogType)],
            DocumentLookupSourceMetadata document => document.DocumentTypes.Select(type => (DocumentKind(type), type)),
            _ => []
        };

    private static BusinessObjectKind DocumentKind(string typeCode)
        => typeCode == AccountingDocumentTypeCodes.GeneralJournalEntry
            ? BusinessObjectKind.GeneralJournalEntry
            : BusinessObjectKind.Document;

    private static bool Allows(IReadOnlyCollection<string>? types, string type)
        => types is null || types.Contains(type, StringComparer.OrdinalIgnoreCase);

    private static string Location(string? partCode, string? label, string column)
    {
        var field = label ?? column.Replace('_', ' ');
        return partCode is null ? field : $"{partCode} / {field}";
    }
}
