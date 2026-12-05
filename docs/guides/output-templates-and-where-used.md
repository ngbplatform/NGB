# Output templates and Where used

The shared editor uses a module's embedded workbook when a document has a registered print template. The report download uses the selected report's streaming executor, including its variant, column order, filters and grouping. Omitting the registration selects the platform's universal output.

## Add a document print template

For an application document called `shop.delivery`, create a workbook with one worksheet called `Delivery`. Enter the following cells. The example assumes the owning document metadata declares a part named `lines` with a decimal `quantity` column.

| Cell | Content |
| --- | --- |
| A1 | Delivery |
| A2 | Number |
| B2 | <code v-pre>{{Number}}</code> |
| A3 | Quantity dispatched |
| A4 | <code v-pre>{{quantity}}</code> |

Merge A1:B1, set a width for each column, and choose an explicit RGB fill and a font for the title. In Excel's Name Manager, create three workbook-scoped names.

| Name | Refers to |
| --- | --- |
| Header | `=Delivery!$A$1:$B$2` |
| Header_lines | `=Delivery!$A$3:$B$3` |
| Rows_lines | `=Delivery!$A$4:$B$4` |

Save the workbook as `Documents/OutputTemplates/Delivery.xlsx` in the project that implements the definitions contributor. Add it to the project with an explicit resource name.

```xml
<ItemGroup>
  <EmbeddedResource Include="Documents/OutputTemplates/Delivery.xlsx"
                    LogicalName="Shop.OutputTemplates.Delivery.xlsx" />
</ItemGroup>
```

Register the resource from the module's `IDefinitionsContributor` implementation using its own contributor type as the assembly marker.

```csharp
builder.AddOutputTemplate<ShopDefinitionsContributor>(
    OutputTemplateKind.DocumentPrint,
    "shop.delivery",
    "Shop.OutputTemplates.Delivery.xlsx");
```

Open a saved delivery and select **Print**. The preview binds the persisted record, including the enriched lookup labels. The caller needs the document's View and Print permissions. The document number, display value and status are available as `Number`, `Display` and `Status`. Other placeholders use the exact column name in the head or current part. A declared nullable field can print a blank. An unknown parameter or part fails validation and identifies the registered template.

## Workbook contract

Use workbook-scoped rectangular ranges beginning in column A. Named ranges appear in worksheet order and occupy distinct rows. Static document areas are `Header`, `Totals` and `Footer`. For each part, use `Rows_<partCode>` and an optional `Header_<partCode>`. A repeating area can span several rows. Its header repeats on a printed page when the table spans a page break. Keep each merge inside one area. Include spacing as rows within an area. Each binding occupies an entire cell. In a document’s `Totals` area, <code v-pre>{{Sum.lines.quantity}}</code> adds the saved numeric `quantity` values in the `lines` part. An empty part totals zero.

For report downloads, register `OutputTemplateKind.ReportExport` and the canonical report code. Use a static `Header` containing <code v-pre>{{Title}}</code> and optionally <code v-pre>{{Subtitle}}</code>. Create one single-cell area for each of `ReportHeader`, `ReportGroup`, `ReportDetail`, `ReportSubtotal` and `ReportTotal`. Enter <code v-pre>{{value}}</code> in each and apply the desired formatting. The exporter repeats that cell's style across the actual result columns. A full-width header merge expands to the width of the selected layout. Report execution supplies the numbers, dates and totals. Worksheet splits repeat the header.

The contract accepts single-sheet XLSX packages, shared or inline plain text, RGB styling, row heights, column widths, borders, wrapping, horizontal alignment and the 1900 date system. Use Letter or A4 paper, portrait or landscape, and margins in inches. For a static logo, insert one embedded PNG using a one-cell drawing anchor with zero offsets. Place it in an empty cell of the initial Header and give that row enough height. In report templates anchor it in column A so it survives a single-column layout. PNG limits are 512 KiB and 2048 pixels per dimension. Source packages allow up to 64 entries and 8 MiB uncompressed. A document preview allows 100,000 cells and two million text characters.

Use built-in numeric and date formats or common decimal patterns such as `#,##0.00##`, `0%` and `yyyy-mm-dd`. Formula cells, external relationships, macros, charts, linked pictures, conditional formatting, rich text, overlapping areas and unsupported number formats produce configuration errors. Use an application-calculated field for business totals. Every template is parsed from its owning assembly. Registrations are unique by kind and target code.

Keep rows visible in named areas and use solid fills. A hidden output row or a gradient fill fails validation. The print preview represents each styled border edge with a single rule. Use explicit RGB colors for consistent print and export. The default dark font from theme color 1 is also supported.

## Find direct references

Open a saved catalog item or document and choose **More actions → Related views → Where used**. The sidebar shows the open record’s display name and groups referring records by type. Each group can be collapsed. The total below the search box and the count beside each group title include all matching records available to the current user. A record counts once even if several fields, rows or relationships refer to the target. Each row shows the referring record and its status. Search the full authorized result by name or document number, select **Load more** to continue, or **Refresh** to reread the current data. Selecting a source opens its editor.

Grant **View Where Used** on the target type to users who need this action. View access to the target and the referring type is also required. Document Flow has its own permission. Active administrators receive access through the existing administrator rules. The same visibility rules apply to the REST endpoint, searches, page continuations and the read-only MCP tool.

A module declares ordinary references in its document and catalog lookup metadata. The platform queries matching typed fields and registered document relationships directly. A storage-only document field can declare `ReferenceTarget` and an `EquivalentRelationshipCode` where the owning module maintains the corresponding edge. Register an index on a frequently searched reference column in the owning module's migration when its query plan justifies it.

The REST route is `GET /api/business-objects/where-used`. Supply `kind`, `typeCode` and `objectId`, plus optional `search`, `limit` (1–100) and `cursor`. Pass back the next cursor with the original target and search. For MCP, call `ngb_where_used` with a `target` object containing `kind`, `typeCode` and `id`. The response includes the total and counts by type across all matching records. Each returned item identifies a source and its usage locations, including repeated occurrences.

The sidebar includes saved drafts, posted documents and records marked for deletion while the caller can still read them. It follows one incoming reference. Register movements, audit events, notes, attachments and GUIDs without reference metadata do not contribute results. Physically removed owners disappear on refresh.

## Included Trade workbooks

| Directory in NGB.Trade | Workbooks |
| --- | --- |
| Documents/OutputTemplates | SalesInvoice.xlsx, PurchaseReceipt.xlsx, CustomerReturn.xlsx, InventoryTransfer.xlsx, CustomerPayment.xlsx |
| Reports/OutputTemplates | InventoryBalances.xlsx, CurrentItemPrices.xlsx, SalesByCustomer.xlsx |

Property Management, Agency Billing, CRM and external applications can use the same registry. Only Trade ships these eight examples.
