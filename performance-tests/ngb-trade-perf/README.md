# Trade Performance Tests

This package is the Trade vertical extension point for the shared NGB performance framework.

The smoke profile checks authentication, health, metadata and reports.

```bash
cd performance-tests
cp ngb-trade-perf/.env.example ngb-trade-perf/.env.local
./scripts/run-k6.sh --env-file ngb-trade-perf/.env.local --test ngb-trade-perf/src/tests/smoke.ts
```

## Output and reference workloads

The Trade integration fixture starts PostgreSQL, Keycloak and the application, creates the demo data and a 120-line sales invoice, and runs k6 with the authenticated session. From the repository root, run:

```sh
NGB_TRADE_OUTPUT_PERFORMANCE_DIR="$PWD/artifacts/verification/trade-output/performance" \
  dotnet test NGB.Trade.Api.IntegrationTests -c Release --filter 'FullyQualifiedName~McpVerticalTests'
```

Four virtual users each perform 25 iterations. The workload checks an empty reference target, the first and next pages of a referenced invoice, its distinct owners, the long print preview, Inventory Balances and the universal Trial Balance XLSX. The JSON reports include request percentiles, business checks, process allocation and starting and ending working set. Each run writes to the chosen directory.

Set `NGB_PERF_UNIVERSAL_ONLY=true` to restrict the comparison to the universal Trial Balance XLSX export. Set `NGB_PERF_ENABLE_WRITES=true` to create, edit, post and repost separate purchase receipts. The integration fixture runs these operations on its disposable database after the read-only checks. When running k6 directly against an existing seeded environment, set `NGB_PERF_AS_OF` to its business date and supply the normal framework credentials.

The PostgreSQL volume test records warm page latency and the actual provider query plans for one million and ten million table-part rows, including a target with 100,000 occurrences. It uses a transaction-scoped test table and rolls back the seeded owners.

```sh
NGB_REFERENCE_PERFORMANCE_DIR="$PWD/artifacts/verification/trade-output/performance" \
  dotnet test NGB.Runtime.IntegrationTests -c Release --filter 'FullyQualifiedName~ReferenceUsageVolumeTests'
```
