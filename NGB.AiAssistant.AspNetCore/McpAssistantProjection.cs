using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using NGB.Contracts.Audit;
using NGB.Contracts.Metadata;
using NGB.Contracts.Reporting;
using NGB.Mcp;
using NGB.Mcp.Tools;

namespace NGB.AiAssistant.AspNetCore;

/// <summary>Removes UI layout overhead from authorized MCP results without changing their business scope.</summary>
internal static class McpAssistantProjection
{
    private const string RecordFiltering = "These filters govern record lists only, not reports. "
        + "Missing fields or filters do not establish that a calculated balance, count or total is unavailable. "
        + "For those measures, discover reports with ngb_list_reports and inspect matching definitions before concluding. "
        + "Only filters listed here support structured record-list selection. "
        + "Compare every requested criterion with these filters before reading a page. "
        + "If a requested field has no filter, this list cannot answer that selection. "
        + "Do not use unfiltered pages or text search to simulate the missing filter. "
        + "An explicitly requested sample or unfiltered list is different from a filtered business question. "
        + "Text search finds supplied record names or numbers. Field filters map declared codes directly "
        + "to string values, not objects. Use an explicitly supplied ID in its matching field filter, "
        + "not as the listed record's own ID or a text search. Request includeTotal for an exact matching record count.";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    internal static JsonElement Create(string tool, JsonElement data, IDictionary<string, object?> arguments)
    {
        object result = tool switch
        {
            McpToolNames.GetMetadata => Metadata(data.Deserialize<MetadataResult>(Json)!),
            McpToolNames.GetReportDefinition => Definition(data.Deserialize<ReportDefinitionDto>(Json)!),
            McpToolNames.ExecuteReport => Report(data.Deserialize<ReportExecutionResponseDto>(Json)!, arguments),
            McpToolNames.ListMetadata => MetadataPage(data.Deserialize<MetadataPage>(Json)!),
            McpToolNames.ListReports => Reports(data.Deserialize<ReportsResult>(Json)!),
            McpToolNames.GetRecord => Record(data),
            McpToolNames.ListRecords => Records(data, arguments),
            McpToolNames.Search => Search(data.Deserialize<SearchResult>(Json)!, arguments),
            McpToolNames.GetAuditHistory => Audit(data.Deserialize<AuditLogPageDto>(Json)!),
            _ => data
        };

        return JsonSerializer.SerializeToElement(result, Json);
    }

    private static object Metadata(MetadataResult metadata)
        => metadata switch
        {
            { Document: { } document } => new
            {
                kind = "document",
                typeCode = document.DocumentType,
                name = document.DisplayName,
                hasNumber = document.Presentation?.HasNumber,
                fields = Fields(document.List),
                formFields = FormFields(document.Form),
                filters = document.List?.Filters ?? [],
                parts = document.Parts?.Select(part => new { part.PartCode, part.Title, fields = Fields(part.List) }),
                filtering = RecordFiltering
            },
            { Catalog: { } catalog } => new
            {
                kind = "catalog",
                typeCode = catalog.CatalogType,
                name = catalog.DisplayName,
                fields = Fields(catalog.List),
                formFields = FormFields(catalog.Form),
                filters = catalog.List?.Filters ?? [],
                parts = catalog.Parts?.Select(part => new { part.PartCode, part.Title, fields = Fields(part.List) }),
                filtering = RecordFiltering
            },
            { Report: { } report } => Definition(report),
            _ => metadata
        };

    private static object? Fields(ListMetadataDto? list)
        => list?.Columns.Select(column => new
        {
            column.Key,
            column.Label,
            column.DataType,
            column.Lookup,
            column.Options
        });

    private static object? FormFields(FormMetadataDto? form)
        => form?.Sections
            .SelectMany(section => section.Rows)
            .SelectMany(row => row.Fields)
            .Select(field => new
            {
                field.Key,
                field.Label,
                field.DataType,
                field.Lookup,
                field.Options
            });

    private static object Definition(ReportDefinitionDto definition)
        => new
        {
            definition.ReportCode,
            definition.Name,
            definition.Description,
            definition.Mode,
            definition.Dataset,
            parameters = definition.Parameters ?? [],
            filters = definition.Filters ?? [],
            definition.DefaultLayout,
            definition.Capabilities,
            execution = new
            {
                tool = McpToolNames.ExecuteReport,
                resultView = "For overall totals use resultView=totals and omit request.limit. This returns existing total rows only, "
                    + "with bounded pages. For entries or category breakdowns use full and read all required pages. "
                    + "Present the returned category assignments and amounts; do not invent category subtotals absent from the report.",
                paging = "Page controls belong inside request: request.limit is a number and request.cursor is a string. Neither is a top-level argument or a business parameter.",
                parameters = "request.parameters maps parameter codes to strings, including boolean and numeric values. Dates use yyyy-MM-dd.",
                filters = "request.filters maps field codes to objects containing value, not bare values. Use each lookup's declared kind and type.",
                groupPath = "To expand a returned row, copy its childrenPath to request.groupPath. "
                    + "AllowsRowGroups and AllowsDetailFields control layout customization, not expansion of returned rows."
            },
            scope = "Required filters restrict the report scope. Do not omit them or substitute a different scope. "
                + "A requirement of this report is not necessarily a requirement of the user's task. "
                + "If this scope or measure differs, check any remaining relevant definitions from the report listing. "
                + "A listing from offset zero with hasMore=false already contains every authorized report. "
                + "Metadata, keyword search and larger page sizes cannot reveal additional reports. "
                + "If none of those definitions supports the requested measure for this subject, end the turn with "
                + "a short explanation in business language. Omit unrelated report requirements and internal field names or flags. "
                + "Do not search for substitute records, enumerate business records or read document effects to reconstruct an unsupported measure. "
                + "When the user asks for all records, a mandatory single-record filter is a scope mismatch, "
                + "not missing user input. Do not ask the user to choose one record or substitute that record's total. "
                + "Each lookup needs an identity of its declared kind and type. A current-page ID from another type "
                + "is not that lookup value; matching UUID syntax does not make identities interchangeable. "
                + "Ask for a record only when this report matches the user's measure and scope but needs a genuinely "
                + "unspecified subject. Do not search or list possible replacements, use the current record's display "
                + "as a search for another type, or run reports for candidates."
        };

    private static object MetadataPage(MetadataPage page)
        => new
        {
            page.Items,
            page.Offset,
            page.Limit,
            page.HasMore,
            typeCounts = !page.HasMore && page.Offset == 0
                ? page.Items
                    .GroupBy(item => item.Kind.ToCode())
                    .ToDictionary(group => group.Key, group => group.Count())
                : null,
            evidence = "Items and typeCounts describe available type definitions, not stored business records. "
                + "They cannot establish a record count, an empty selection or a business total. "
                + "To list matching records, call ngb_get_metadata for the listed type, then ngb_list_records. "
                + "Pass a related ID and date supplied by the user directly as declared string filters. "
                + "Those values do not require a separate record lookup."
        };

    private static object Reports(ReportsResult page)
        => new
        {
            page.Items,
            page.Offset,
            page.Limit,
            page.HasMore,
            definitions = "Report summaries do not declare required inputs or scope restrictions. "
                + "Read relevant definitions before deciding whether they can answer the question. "
                + "Match lookup inputs by their declared kind and type, not by field labels or UUID syntax. "
                + "hasMore=false ends this listing: do not request further offsets. If this complete listing and "
                + "its relevant definitions establish no matching measure and scope, explain the limitation and stop. "
                + "Searching stored records or substituting another entity cannot add a missing report capability.",
            count = !page.HasMore && page.Offset == 0
                ? (int?)page.Items.Count
                : null
        };

    private static object Search(SearchResult result, IDictionary<string, object?> arguments)
        => new
        {
            criteria = arguments,
            result.Items,
            result.Truncated,
            result.UnavailableSources,
            evidence = "These matches establish record identities, not business measures or calculated states. "
                + "For a request to find a record, return its matching business display as plain text. "
                + "Use its verified link when the user asks to open it. Both requests can be answered from this result. "
                + "When a supplied name or number has no match, do not substitute the current page's record "
                + "or another search hit. Report only what this search establishes, preserving its completeness limits. "
                + "For a business count, balance or total, use the matching identity as input to an existing report: "
                + "discover reports with ngb_list_reports and read the selected definition. Do not enumerate these hits to calculate a total. "
                + "For a simple count of records matching a name, use ngb_list_records with search and includeTotal=true."
        };

    private static object Records(JsonElement data, IDictionary<string, object?> arguments)
    {
        var result = data.Deserialize<JsonObject>(Json)!;
        result["criteria"] = JsonSerializer.SerializeToNode(arguments, Json);
        result["evidence"] = "A missing or null total means the exact record count is unknown. "
            + "Limit is a page bound, not a count. HasMore or a cursor establishes only that additional pages exist. "
            + "The returned rows cover this request's search and filters only; they do not establish an exhaustive result for other criteria. "
            + "In particular, an empty direct relationship lookup does not establish that a parent has no "
            + "records through its descendants. Include descendants only when the filter contract supports it. "
            + "Neither an empty record list nor the absence of active records establishes a zero financial balance. "
            + "If a requested criterion has no declared filter, explain that limitation instead of presenting "
            + "matching sample rows as the requested selection. A sample is appropriate only when explicitly requested. "
            + "Use the returned fields to answer the question. Read individual records only for requested information "
            + "missing from these rows, not to verify that the server applied its declared filters.";

        return result;
    }

    private static object Record(JsonElement data)
    {
        var result = data.Deserialize<JsonObject>(Json)!;
        result["subject"] = "This read establishes only the returned record's identity and fields. "
            + "typeName identifies the actual record type. lookupFields declares direct reference targets from its metadata. "
            + "Use each declared lookup's kind and type with that field's value; a document lookup with multiple types "
            + "still needs the actual target type. A UUID without a matching lookup declaration does not identify its target type. "
            + "Never try that UUID under different types or search it to discover a different record. "
            + "When lookupFields is absent, read metadata to establish the target before following a reference. "
            + "Do not search a UUID as a record name or infer the target type from the field's name. "
            + "If its actual type differs from the user's reference to 'this' record and no direct reference "
            + "field identifies the requested record, stop and ask which record they mean. Do not search "
            + "for a replacement by entity category, shared address, parent or party. A unique search hit "
            + "would still not establish the intended subject. Use the record's display to identify it; "
            + "only its number field establishes its own business number, not digits in a related display.";

        return result;
    }

    private static object Audit(AuditLogPageDto page)
        => new
        {
            page.Limit,
            page.NextCursor,
            endReached = page.NextCursor is null,
            paging = "nextCursor is a continuation position, not proof that further events exist. "
                + "A short or empty items array can result from access filtering and does not establish the end. "
                + "Continue with afterOccurredAtUtc=nextCursor.occurredAtUtc and afterAuditEventId=nextCursor.auditEventId "
                + "until nextCursor is null. "
                + "If you stop before that, further events are unverified, not confirmed.",
            items = page.Items.Select(item => new
            {
                item.AuditEventId,
                occurredAt = item.OccurredAtUtc,
                item.Actor,
                actorRecorded = item.Actor is not null,
                action = Label(item.ActionCode),
                metadata = ReadJson(item.MetadataJson),
                changes = item.Changes
                    .Where(change => !change.FieldPath.EndsWith("updated_at_utc", StringComparison.OrdinalIgnoreCase))
                    .Select(change => new
                    {
                        field = Label(change.FieldPath),
                        before = ReadJson(change.OldValueJson),
                        after = ReadJson(change.NewValueJson)
                    })
            })
        };

    private static string Label(string value)
        => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(value
            .Replace("_utc", "", StringComparison.OrdinalIgnoreCase)
            .Replace('_', ' ')
            .Replace('.', ' '));

    private static JsonElement? ReadJson(string? value)
    {
        if (value is null)
            return null;

        try
        {
            return JsonSerializer.Deserialize<JsonElement>(value);
        }
        catch (JsonException)
        {
            return JsonSerializer.SerializeToElement(value);
        }
    }

    private static object Report(ReportExecutionResponseDto report, IDictionary<string, object?> arguments)
    {
        var totalsOnly = arguments.TryGetValue("resultView", out var view)
            && JsonSerializer.SerializeToElement(view, Json).ValueEquals("totals");

        var rows = totalsOnly
            ? report.Sheet.Rows.Where(row => row.RowKind is ReportRowKind.Total or ReportRowKind.Subtotal).ToArray()
            : report.Sheet.Rows;

        return new
        {
            criteria = arguments,
            report.Offset,
            report.Limit,
            totalReportRows = report.Total,
            report.HasMore,
            report.NextCursor,
            evidence = "totalReportRows counts report rows. Read the requested measure from its cells, including detail cells in summary reports. "
                + "Results apply to the execution criteria. Empty rows alone do not prove zero. Partial detail or one related record "
                + "cannot establish a population total. When hasMore is true, follow nextCursor for missing rows or a final-page total.",
            resultView = totalsOnly ? "totals" : "full",
            omittedRows = totalsOnly ? report.Sheet.Rows.Count - rows.Count : (int?)null,
            projection = totalsOnly
                ? "Only existing total/subtotal rows are shown. Other rows were omitted, not absent. "
                    + "Paging describes the complete application report. If no total row was returned and the report itself provides "
                    + "the requested measure, start a full view with the same criteria to read its measure cells."
                : null,
            report.Sheet.Meta?.Title,
            report.Sheet.Meta?.Subtitle,
            report.Sheet.Meta?.IsPivot,
            report.Sheet.Meta?.HasColumnGroups,
            sheetDiagnostics = report.Sheet.Meta?.Diagnostics,
            columns = report.Sheet.Columns.Select(column => new { column.Code, column.Title, column.DataType, column.SemanticRole }),
            headerRows = report.Sheet.HeaderRows is { } headers ? Rows(headers, []) : null,
            rows = Rows(rows, report.Sheet.Columns),
            drilldown = rows.Any(row => row.ChildrenPath is not null)
                ? "This result contains expandable rows. To read a row's contributing entries, call ngb_execute_report "
                    + "with the same reportCode, filters and parameters, copy that row's childrenPath into request.groupPath, "
                    + "and omit request.cursor and request.offset. Layout customization flags do not disable this expansion."
                : null,
            report.Diagnostics
        };
    }

    private static object Rows(IReadOnlyList<ReportSheetRowDto> rows, IReadOnlyList<ReportSheetColumnDto> columns)
        => rows.Select(row => new
        {
            row.RowKind,
            outlineLevel = row.OutlineLevel != 0 ? row.OutlineLevel : (int?)null,
            isExpanded = !row.IsExpanded ? false : (bool?)null,
            row.GroupKey,
            row.SemanticRole,
            row.ChildrenPath,
            cells = row.Cells.Select((cell, index) => new
            {
                cell.Value,
                display = IsRawDisplay(cell) ? null : cell.Display,
                valueType = row.Cells.Count == columns.Count && cell.ValueType == columns[index].DataType
                    ? null
                    : cell.ValueType,
                cell.SemanticRole,
                colSpan = cell.ColSpan != 1 ? cell.ColSpan : (int?)null,
                rowSpan = cell.RowSpan != 1 ? cell.RowSpan : (int?)null
            })
        });

    private static bool IsRawDisplay(ReportCellDto cell)
        => cell.Value is { } value && cell.Display == (value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : value.GetRawText());
}
