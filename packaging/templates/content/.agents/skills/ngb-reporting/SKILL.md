---
name: ngb-reporting
description: Add or extend NGB canonical/composable reports, datasets, provider-side paging, totals, downloads and report UI.
---

Use for reporting contracts and execution. A request to display existing data does
not authorize changing the underlying business calculation.

Every report needs meaningful drill-down. Follow the exact
[time-field and action contracts](../../../ai/vendor/references/reporting.md#time-fields-and-drill-down).
For paged composable reports, expand a group by passing its returned
`ChildrenPath` as `GroupPath`. Verify source document links on the detail page.
Execute every registered report through its endpoint with valid parameters;
query-level aggregate tests alone do not exercise report definitions/rendering.

Compare independently built dataset metadata by value. Direct record equality
can compare collection references. For the JSON contract, use
`JsonElement.DeepEquals` as in the [dataset contract tests](../../../ai/vendor/references/reporting.md#dataset-contract-tests).

1. Read [reporting contracts](../../../ai/vendor/references/reporting.md). Select the supported
   definition/dataset/executor role and inspect its exact installed signature.
2. Freeze expected rows, totals, grouping, filters and drilldown targets. Declare
   permission and feature prerequisites independently of presentation.
3. Implement bounded provider queries, stable sorting/cursors and cancellation.
   Apply row selection as a set; keep totals and visible rows under identical scopes.
4. Use the public shared UI exports. Test multiple pages, tied keys, stale cursors,
   empty results, export cancellation and unauthorized dimensions.
5. Run `node infrastructure/ngb.mjs validate --profile build` and
   `node infrastructure/ngb.mjs test --profile all`; measure query count and
   representative volume separately.

Done: known rows/totals reconcile across UI, pages and exports, and the selected
execution path remains authorized and bounded.

Apply the [business outcome checks](../../../ai/vendor/references/business-outcome-checks.md)
and the named-outcome browser gate before claiming the generated workflow complete.

Verify every historical measure before and after the later event that can affect its eligibility.
Follow [server acceptance](../../../ai/vendor/references/server-acceptance.md).

For Excel output, register the report workbook and keep the effective columns and row kinds from the executed layout. Verify the typed cells of a downloaded workbook after changing groups or filters. See [report output templates](../../../ai/vendor/references/reporting.md).
