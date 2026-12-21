using Dapper;
using NGB.Contracts.BusinessObjects;
using NGB.Persistence.BusinessObjects;
using NGB.Persistence.UnitOfWork;
using NGB.PostgreSql.Internal;
using NGB.Tools.Diagnostics;

namespace NGB.PostgreSql.Readers;

internal sealed class PostgresReferenceUsageReader(IUnitOfWork uow) : IReferenceUsageReader
{
    public Task<ReferenceUsagePage> ReadAsync(
        Guid targetId,
        IReadOnlyList<ReferenceUsageSource> sources,
        BusinessObjectRef? after,
        string? search,
        int limit,
        CancellationToken ct)
        => NgbTrace.MeasureAsync(
            DiagnosticOperations.WhereUsedDatabaseRead,
            (Service: this, targetId, sources, after, search, limit),
            static (state, token) => state.Service.ReadCoreAsync(
                state.targetId,
                state.sources,
                state.after,
                state.search,
                state.limit,
                token),
            ct);

    private async Task<ReferenceUsagePage> ReadCoreAsync(
        Guid targetId,
        IReadOnlyList<ReferenceUsageSource> sources,
        BusinessObjectRef? after,
        string? search,
        int limit,
        CancellationToken ct)
    {
        var query = BuildQuery(targetId, sources, after, search, limit);
        if (query is null)
            return new([], null);

        await uow.EnsureConnectionOpenAsync(ct);
        var (sql, parameters) = query.Value;
        var rows = await uow.Connection
            .QueryAsync<UsageRow>(new CommandDefinition(sql, parameters, uow.Transaction, cancellationToken: ct));

        var usageRows = rows as UsageRow[] ?? rows.ToArray();
        var items = usageRows
            .Where(row => row.Id.HasValue)
            .GroupBy(row => (row.Source, row.Id))
            .Select(group => ToItem(sources[group.Key.Source], group))
            .ToArray();

        var groups = usageRows.Where(row => !row.Id.HasValue).Select(row =>
            {
                var source = sources[row.Source];
                return new ReferenceUsageGroup(source.Kind, source.TypeCode, source.Label, row.Occurrences);
            })
            .ToArray();

        return new(items, null) { Groups = groups };
    }

    internal static (string Sql, DynamicParameters Parameters)? BuildQuery(
        Guid targetId,
        IReadOnlyList<ReferenceUsageSource> sources,
        BusinessObjectRef? after,
        string? search,
        int limit)
    {
        var parameters = new DynamicParameters(new { Target = targetId, Search = search, Limit = limit });
        var tables = new List<string>();
        var candidates = new List<string>();
        var details = new List<string>();
        var counts = new List<string>();

        for (var i = 0; i < sources.Count; i++)
        {
            var source = sources[i];
            var order = after is { } key ? Compare(source, key) : 1;
            var catalog = source.Kind == BusinessObjectKind.CatalogItem;
            var owner = catalog ? "catalog_id" : "document_id";
            var hits = new List<string>();
            parameters.Add($"Type{i}", source.TypeCode);
            if (order == 0)
                parameters.Add("AfterId", after!.Value.Id);

            for (var f = 0; f < source.Fields.Count; f++)
            {
                var field = source.Fields[f];
                var table = Identifier(field.Table);
                var column = Identifier(field.Column);
                hits.Add($"""
                    SELECT {owner} AS id, {f} AS field, NULL::text AS relationship
                      FROM {table}
                     WHERE {column} = @Target
                    """);
            }

            if (source.Relationships.Count > 0)
            {
                parameters.Add($"Codes{i}", source.Relationships.Keys.ToArray());
                hits.Add($"""
                    SELECT r.from_document_id AS id, -1 AS field, r.relationship_code_norm AS relationship
                      FROM document_relationships r
                      JOIN documents source ON source.id = r.from_document_id AND source.type_code = @Type{i}
                     WHERE r.to_document_id = @Target AND r.relationship_code_norm = ANY(@Codes{i})
                    """);
            }

            tables.Add($"hits{i} AS NOT MATERIALIZED ({string.Join(" UNION ALL ", hits)})");
            var core = catalog ? "catalogs" : "documents";
            var type = catalog ? "catalog_code" : "type_code";
            var head = Identifier(source.HeadTable);
            var displayColumn = source.DisplayColumn is null ? null : Identifier(source.DisplayColumn);
            var join = displayColumn is null ? "" : $"LEFT JOIN {head} h ON h.{owner} = c.id";
            var display = displayColumn is null ? "" : $"NULLIF(h.{displayColumn}::text, ''), ";
            display = $"COALESCE({display}{(catalog ? "" : "NULLIF(c.number, ''), ")}c.id::text)";
            var status = catalog ? "CASE WHEN c.is_deleted THEN 'Marked for deletion' ELSE 'Active' END"
                : "CASE c.status WHEN 1 THEN 'Draft' WHEN 2 THEN 'Posted' WHEN 3 THEN 'Marked for deletion' END";
            var match = search is null ? "" : $" AND strpos(lower({display}), lower(@Search)) > 0";
            if (search is not null && !catalog)
                match = $" AND (strpos(lower({display}), lower(@Search)) > 0 OR strpos(lower(c.number), lower(@Search)) > 0)";

            tables.Add($"""
                owners{i} AS MATERIALIZED (
                    SELECT c.id, {display} AS display, {status} AS status
                      FROM (SELECT DISTINCT id FROM hits{i}) owners
                      JOIN {core} c ON c.id = owners.id AND c.{type} = @Type{i}
                      {join}
                     WHERE TRUE{match})
                """);
            counts.Add($"""
                SELECT {i} AS source, NULL::uuid AS id, NULL::text AS display, NULL::text AS status,
                       NULL::int AS field, NULL::text AS relationship, count(*) AS occurrences
                  FROM owners{i}
                HAVING count(*) > 0
                """);
            var seek = order switch
            {
                < 0 => " WHERE FALSE",
                0 => " WHERE id > @AfterId",
                _ => ""
            };
            candidates.Add($"(SELECT {i} AS source, * FROM owners{i}{seek} ORDER BY id LIMIT @Limit)");
            details.Add($"""
                SELECT p.source, p.id, p.display, p.status, h.field, h.relationship, count(*) AS occurrences
                  FROM page p
                  JOIN hits{i} h ON h.id = p.id
                 WHERE p.source = {i}
                 GROUP BY p.source, p.id, p.display, p.status, h.field, h.relationship
                """);
        }

        if (candidates.Count == 0)
            return null;

        tables.Add($"page AS MATERIALIZED (SELECT * FROM ({string.Join(" UNION ALL ", candidates)}) objects ORDER BY source, id LIMIT @Limit)");
        var sql = $"WITH {string.Join(", ", tables)} {string.Join(" UNION ALL ", counts.Concat(details))} ORDER BY source, id, field, relationship";
        return (sql, parameters);
    }

    private static ReferenceUsageItem ToItem(
        ReferenceUsageSource source,
        IGrouping<(int Source, Guid? Id), UsageRow> usageRows)
    {
        var first = usageRows.First();
        var mirrored = usageRows
            .Where(x => x.Field >= 0)
            .Select(x => source.Fields[x.Field].MirroredRelationship)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var locations = usageRows
            .Where(row => row.Field >= 0 || !mirrored.Contains(row.Relationship))
            .Select(row => new ReferenceUsageLocation(
                row.Field >= 0 ? source.Fields[row.Field].Label : source.Relationships[row.Relationship!],
                row.Occurrences))
            .ToArray();

        return new(
            new(source.Kind, source.TypeCode, first.Id!.Value),
            source.Label,
            first.Display,
            first.Status,
            locations);
    }

    private static int Compare(ReferenceUsageSource source, BusinessObjectRef position)
    {
        var order = source.Kind.CompareTo(position.Kind);

        return order != 0
            ? order
            : string.CompareOrdinal(source.TypeCode, position.TypeCode);
    }

    private static string Identifier(string value)
    {
        PostgresSqlIdentifiers.EnsureOrThrow(value, "reference usage");
        return $"\"{value}\"";
    }

    private sealed class UsageRow
    {
        public int Source { get; init; }
        public Guid? Id { get; init; }
        public string Display { get; init; } = "";
        public string Status { get; init; } = "";
        public int Field { get; init; }
        public string? Relationship { get; init; }
        public long Occurrences { get; init; }
    }
}
