import { check } from 'k6';
import type { Options } from 'k6/options';

import { NgbHttpClient } from '../../../ngb-performance-tests-framework/src/core/httpClient.ts';
import { withSummaryTrendStats } from '../../../ngb-performance-tests-framework/src/core/summary.ts';
import { createNgbScenarioContext } from '../../../ngb-performance-tests-framework/src/scenarios/scenarioBuilder.ts';

const universalOnly = __ENV.NGB_PERF_UNIVERSAL_ONLY === 'true';
const writes = __ENV.NGB_PERF_ENABLE_WRITES === 'true';
const thresholds: NonNullable<Options['thresholds']> = {
  checks: ['rate==1'],
  http_req_failed: ['rate==0'],
  'http_req_duration{operation:universal-export}': ['p(95)<2000'],
};
if (!universalOnly) {
  thresholds['http_req_duration{operation:usage-empty}'] = ['p(95)<=100'];
  thresholds['http_req_duration{operation:usage-first}'] = ['p(95)<=200'];
  thresholds['http_req_duration{operation:usage-next}'] = ['p(95)<=200'];
  thresholds['http_req_duration{operation:custom-print}'] = ['p(95)<2000'];
  thresholds['http_req_duration{operation:custom-export}'] = ['p(95)<2000'];
}

if (writes) {
  for (const operation of ['create', 'save', 'post', 'repost']) {
    thresholds['http_req_duration{operation:' + operation + '}'] = ['p(95)<2000'];
  }
}

export const options = withSummaryTrendStats({
  scenarios: {
    trade: {
      executor: 'per-vu-iterations', vus: 4, iterations: 25, maxDuration: '4m',
      tags: { vertical: 'trade', scenario: 'trade.output-and-references' },
    },
  },
  thresholds,
});

interface Order {
  id: string;
  payload: { fields: { notes: string } };
}

interface Fixture {
  referenced: string;
  empty: string;
  date: string;
  receipt?: { vendor: string; warehouse: string; item: string };
}

function client(): NgbHttpClient {
  const token = __ENV.NGB_PERF_ACCESS_TOKEN;
  if (token) {
    const apiBaseUrl = __ENV.NGB_API_BASE_URL;
    if (!apiBaseUrl) throw new Error('Set NGB_API_BASE_URL when supplying an access token.');
    return new NgbHttpClient({
      env: { apiBaseUrl, vertical: 'trade' },
      tokenProvider: { getAccessToken: () => token },
    });
  }

  return createNgbScenarioContext().http;
}

export function setup(): Fixture {
  const http = client();
  const date = __ENV.NGB_PERF_AS_OF;
  if (!date) throw new Error('Set NGB_PERF_AS_OF to the business date of the seeded Trade data.');
  const fixture: Fixture = { referenced: '', empty: '', date };
  if (writes) {
    const receipts = http.get('/api/documents/trd.purchase_receipt', { query: { limit: 1 } });
    const receiptId = receipts.json('items.0.id');
    const receipt = http.get('/api/documents/trd.purchase_receipt/' + receiptId);
    const vendor = receipt.json('payload.fields.vendor_id.id');
    const warehouse = receipt.json('payload.fields.warehouse_id.id');
    const item = receipt.json('payload.parts.lines.rows.0.item_id.id');
    if (typeof vendor !== 'string' || typeof warehouse !== 'string' || typeof item !== 'string') {
      throw new Error('A posted Trade purchase receipt with a vendor, warehouse and item is required.');
    }
    fixture.receipt = { vendor, warehouse, item };
  }
  if (universalOnly) return fixture;

  const result = http.get('/api/documents/trd.sales_invoice', { query: { limit: 100 } });
  const orders = result.json('items') as unknown as Order[];
  const referenced = orders.find(order => order.payload.fields.notes === 'Northwind replenishment');
  const empty = orders.find(order => order.payload.fields.notes === 'Multipage print acceptance');
  if (!referenced || !empty) throw new Error('Trade acceptance invoices must be seeded before the mixed workload.');

  return { ...fixture, referenced: referenced.id, empty: empty.id };
}

export default function run(fixture: Fixture): void {
  const http = client();
  if (fixture.receipt) {
    const route = '/api/documents/trd.purchase_receipt';
    const payload = {
      fields: {
        document_date_utc: fixture.date,
        vendor_id: fixture.receipt.vendor,
        warehouse_id: fixture.receipt.warehouse,
        notes: 'k6 purchase receipt',
      },
      parts: { lines: { rows: [{ ordinal: 1, item_id: fixture.receipt.item, quantity: 1, unit_cost: 5, line_amount: 5 }] } },
    };
    const draft = http.post(route, payload, { tags: { operation: 'create' } });
    const id = draft.json('id');
    if (typeof id !== 'string') throw new Error('Unable to create the purchase receipt.');
    payload.fields.notes = 'Updated k6 purchase receipt';
    const saved = http.put(route + '/' + id, payload, { tags: { operation: 'save' } });
    check(saved, { 'saved receipt retains its changed notes': res => res.json('payload.fields.notes') === payload.fields.notes });
    for (const operation of ['post', 'repost']) {
      const result = http.post(route + '/' + id + '/' + operation, undefined, { tags: { operation } });
      check(result, { 'receipt is posted': res => res.status === 200 && res.json('id') === id });
    }
  }

  const period = { from_utc: fixture.date.slice(0, 8) + '01', to_utc: fixture.date };
  const universal = http.post('/api/reports/accounting.trial_balance/export/xlsx', { parameters: period },
    { tags: { operation: 'universal-export' } });
  check(universal, { 'universal workbook': res => res.status === 200 && String(res.body).startsWith('PK') });
  if (universalOnly) return;

  const route = '/api/business-objects/where-used';
  const target = { kind: 'Document', typeCode: 'trd.sales_invoice', objectId: fixture.referenced, limit: 1 };
  const empty = http.get(route, { query: { ...target, objectId: fixture.empty }, tags: { operation: 'usage-empty' } });
  check(empty, { 'empty target has no incoming records': res => res.status === 200 && res.json('items.#') === 0 });
  const first = http.get(route, { query: target, tags: { operation: 'usage-first' } });
  const cursor = first.json('nextCursor');
  check(first, { 'reference first page has continuation': res => res.status === 200 && typeof cursor === 'string' });
  if (typeof cursor === 'string') {
    const next = http.get(route, { query: { ...target, cursor }, tags: { operation: 'usage-next' } });
    check(next, { 'reference continuation returns another owner': res =>
      res.status === 200 && res.json('items.0.source.id') !== first.json('items.0.source.id') });
  }

  const print = http.get('/api/documents/trd.sales_invoice/' + fixture.empty + '/print-preview',
    { tags: { operation: 'custom-print' } });
  check(print, { 'long invoice contains its sheet': res => res.status === 200 && Array.isArray(res.json('sheet.sections')) });
  const workbook = http.post('/api/reports/trd.inventory_balances/export/xlsx', { parameters: { as_of_utc: fixture.date } },
    { tags: { operation: 'custom-export' } });
  check(workbook, { 'inventory workbook': res => res.status === 200 && String(res.body).startsWith('PK') });
}
