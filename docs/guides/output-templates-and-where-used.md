# Output Templates and Reference Explorer {#output-templates-and-where-used}

Document **Print** and report **Download** use the XLSX layout registered by the owning module. Types without a registered layout use the universal print preview or XLSX export. **Where used** shows which saved records refer directly to the open record.

<YouTubeVideo video-id="h72VRim9lnQ" title="Output Templates &amp; Reference Explorer" />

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

Open a saved delivery and select **Print**. For a delivery numbered `DEL-42` with quantities 3 and 5, the preview shows `DEL-42` in the header and two quantity rows under **Quantity dispatched**. Save edits before printing to include them. The preview reads the persisted values and enriched lookup labels. The browser waits for fonts and embedded images before opening the print dialog.

The caller needs `view` and `print` on the document type. When document metadata advertises `hasPrintTemplate`, the shared print page calls `GET /api/documents/{documentType}/{id}/print-preview`. The JSON response contains `title` and a bound `sheet`, with `document` set to null. When the type has no registration, the shared page loads the document through the configured editor and renders the universal layout. Calling the preview endpoint directly for that type returns `title` and `document`, with `sheet` set to null. The endpoint sends `Cache-Control: no-store`.

## Workbook contract

Use workbook-scoped rectangular ranges beginning in column A. Give each area its own rows. The renderer reads them in worksheet order. Keep merges and intentional blank rows inside an area. Each binding occupies an entire cell.

### Document areas

| Document area | Bindings and behavior |
| --- | --- |
| `Header` (required), `Totals` and `Footer` (optional) | Head column names plus `Number`, `Display` and `Status`. Use exact names. A nullable field with no value prints blank. |
| `Rows_<partCode>` | Repeats one or more template rows for each saved part row. Bind columns from that part. |
| `Header_<partCode>` | Optional header for the matching repeating area. Uses head bindings and repeats on printed pages when the table spans a page break. |

In `Totals`, <code v-pre>{{Sum.lines.quantity}}</code> sums the saved values of the named part column. Supported column types are `Decimal`, `Int32` and `Int64`. An empty part totals zero.

### Report areas and download

For report downloads, register `OutputTemplateKind.ReportExport` against the report code. The static `Header` is required. It can contain literal text and optional <code v-pre>{{Title}}</code> and <code v-pre>{{Subtitle}}</code> bindings. Create five more named areas called `ReportHeader`, `ReportGroup`, `ReportDetail`, `ReportSubtotal` and `ReportTotal`. Put one styled <code v-pre>{{value}}</code> cell in each. The exporter uses the matching style across the actual result columns. A full-width title merge follows the selected column count. Worksheet splits repeat the header.

On the report page, choose the layout and filters, then select **Download**. The XLSX endpoint, `POST /api/reports/{reportCode}/export/xlsx`, requires `export` on the report and accepts `layout`, `filters`, `parameters` and `variantCode`. It streams the complete selection. The report executor supplies the rows, typed values and totals. For example, changing the selected columns or grouping in **Inventory Balances** changes the downloaded sheet, using the same workbook for every valid layout. See [report export and worksheet splitting](../architecture/report-execution-results.md#export).

### Formatting and limits

The contract accepts single-sheet XLSX packages, shared or inline plain text, RGB styling, row heights, column widths, borders, wrapping, horizontal alignment and the 1900 date system. Use Letter or A4 paper, portrait or landscape, and margins in inches. For a static logo, insert one embedded PNG using a one-cell drawing anchor with zero offsets. Place it in an empty cell of the initial Header and give that row enough height. In report templates anchor it in column A so it survives a single-column layout. PNG limits are 512 KiB and 2048 pixels per dimension. Source packages allow up to 64 entries and 8 MiB uncompressed. A document preview allows 100,000 cells and two million text characters.

Supported Excel built-in format IDs are `0–4`, `9`, `10`, `14`, `21`, `22` and `49`. Supported custom formats include decimal patterns such as `#,##0.00##` and `0%`, and date/time patterns `yyyy-mm-dd`, `yyyy-mm-dd hh:mm`, `yyyy-mm-dd hh:mm:ss`, `hh:mm` and `hh:mm:ss`. Input templates allow up to 64 named output areas within the first 4,096 rows and 256 columns, 16,384 cells across those areas and 256 merges. Each ZIP entry is limited to 2 MiB.

Registrations are unique by kind and case-insensitive target code. Definitions validation reads the embedded workbook, checks document bindings against the owning metadata and checks report targets against registered report codes. A missing resource, unknown field or part, formula cell, external relationship, macro, chart, linked picture, conditional formatting, rich text, overlapping areas or unsupported number format produces a configuration error for the registration. Correct the workbook or its registration to restore that output.

Keep rows visible in named areas and use solid fills. A hidden output row or a gradient fill fails validation. The print preview represents each styled border edge with a single rule. Use explicit RGB colors for consistent print and export. The default dark font from theme color 1 is also supported.

## Find direct references

Open a saved catalog item, document or general journal entry and choose **More actions → Related views → Where used**. The drawer shows the open record’s display name. Search by referring record name or document number. The total below the search box covers all matching records visible to you, including later pages. Expand or collapse a group such as **Customer Returns (7)** to see the records already loaded. Each row shows the referring record’s display name and a status badge on the right. Select a record to open its editor, **Load more** for the next page, or the **Refresh** icon to reload the first page with the current search.

Grant `view` and `view_where_used` on the target type and `view` on each referring type that the user may see. These grants cover both field references and registered incoming document relationships, including manual links. The separate `view_flow` grant controls opening Document Flow. Active administrators receive access through the platform's administrator rules. The same visibility applies to the drawer, REST and MCP, including searches and counts.

A module declares ordinary references in its document and catalog lookup metadata. The platform queries matching typed fields and registered document relationships directly. A storage-only document field can declare `ReferenceTarget` and an `EquivalentRelationshipCode` where the owning module maintains the corresponding edge. Register an index on a frequently searched reference column in the owning module's migration when its query plan justifies it.

The drawer includes saved drafts, posted documents and readable records marked for deletion. It follows direct incoming references from catalogs and documents. Register movements, audit events, notes, attachments and GUIDs without reference metadata are outside that scope. Physically removed owners disappear on refresh.

### REST and MCP

The REST route is `GET /api/business-objects/where-used`. Supply `kind` (`CatalogItem`, `Document` or `GeneralJournalEntry`), the canonical `typeCode` and the saved record's GUID as `objectId`. For a general journal entry, use `GeneralJournalEntry` with `general_journal_entry`. Optional parameters are `search` (up to 256 characters), `limit` (default 25, range 1–100) and `cursor` (up to 4,096 characters). Send the returned `nextCursor` with the original target and search until it is null. Start again from the first page if the user's access changes.

The page contains `items`, `groups`, `total` and `nextCursor`. Each referring record counts once. The API also returns `locations` on each item, with the label and occurrence count for each field or relationship. For example, a payment that references an invoice through a field and a matching mirrored edge has one field location. A separate manual relationship gives the same payment a second location. It still contributes one to the total.

For the read-only MCP tool `ngb_where_used`, pass the identity in `target` and the search or paging options alongside it. Replace the example GUID with the saved invoice ID. The page is returned in `structuredContent.data`.

```json
{
  "target": {
    "kind": "document",
    "typeCode": "trd.sales_invoice",
    "id": "10000000-0000-4000-8000-000000000001"
  },
  "limit": 25
}
```

## Included Trade workbooks

Document workbooks live in `NGB.Trade/Documents/OutputTemplates` and report workbooks in `NGB.Trade/Reports/OutputTemplates`.

| Workbook | Registered target | Printed or downloaded result |
| --- | --- | --- |
| `SalesInvoice.xlsx` | `trd.sales_invoice` | Billed items, quantities, unit prices, line amounts and invoice total |
| `PurchaseReceipt.xlsx` | `trd.purchase_receipt` | Received items, quantities, unit costs, line amounts and receipt total |
| `CustomerReturn.xlsx` | `trd.customer_return` | Returned items, quantities, unit prices, line amounts and return total |
| `InventoryTransfer.xlsx` | `trd.inventory_transfer` | Source and destination warehouses, transferred items and summed quantity in the final column |
| `CustomerPayment.xlsx` | `trd.customer_payment` | Payer, linked invoice and amount received |
| `InventoryBalances.xlsx` | `trd.inventory_balances` | Composable inventory balances using the selected layout |
| `CurrentItemPrices.xlsx` | `trd.current_item_prices` | Canonical current item prices |
| `SalesByCustomer.xlsx` | `trd.sales_by_customer` | Canonical sales by customer |

The four document line tables use a visible grid and right-aligned numeric columns. Their unshaded total row places bold **Total:** in the penultimate column and the bold amount or quantity in the last column, both right-aligned. All five document layouts place **Notes** in the footer with space above it.

Property Management, Agency Billing, CRM and external applications can use the same registry. Only Trade ships these eight examples.

## Diagnostics

See [Observability & Diagnostics](../architecture/observability.md) for host settings and [Observability Reference](../reference/observability.md) for available measurements.
