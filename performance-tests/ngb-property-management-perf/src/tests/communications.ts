import { check } from 'k6';
import { NgbHttpClient } from '../../../ngb-performance-tests-framework/src/core/httpClient.ts';
import { getNgbScenarioContext, setupNgbAccessToken } from '../../../ngb-performance-tests-framework/src/scenarios/scenarioBuilder.ts';
import type { NgbAuthSetupData } from '../../../ngb-performance-tests-framework/src/scenarios/scenarioTypes.ts';

type Page = { items: { id: string }[]; nextCursor?: string };

export const options = {
  scenarios: {
    history: { executor: 'per-vu-iterations', vus: 4, iterations: 25, maxDuration: '2m' },
  },
  thresholds: {
    checks: ['rate==1'],
    iterations: ['count==100'],
    'http_req_duration{operation:history.first}': ['p(95)<500', 'p(99)<1000'],
    'http_req_duration{operation:history.next}': ['p(95)<500', 'p(99)<1000'],
    http_req_failed: ['rate==0'],
  },
  maxRedirects: 0,
  summaryTrendStats: ['avg', 'min', 'med', 'p(95)', 'p(99)', 'max'],
};

export function setup(): NgbAuthSetupData | null {
  return __ENV.NGB_LOOPBACK_TOKEN ? null : setupNgbAccessToken();
}

function client(data: NgbAuthSetupData | null): NgbHttpClient {
  if (data) return getNgbScenarioContext(data).http;

  const apiBaseUrl = __ENV.NGB_API_BASE_URL;
  const token = __ENV.NGB_LOOPBACK_TOKEN;
  if (!token || !apiBaseUrl || !/^http:\/\/127\.0\.0\.1:\d+$/.test(apiBaseUrl)) {
    throw new Error('The integration fixture requires a loopback API.');
  }
  return new NgbHttpClient({
    env: { apiBaseUrl, vertical: 'property-management' },
    tokenProvider: { getAccessToken: () => token },
  });
}

export default function history(data: NgbAuthSetupData | null): void {
  const http = client(data);
  const seen = new Set<string>();
  let cursor: string | undefined;
  for (const operation of ['history.first', 'history.next']) {
    const response = http.post('/api/communications/history/search', { cursor }, {
      tags: { operation },
      expectedStatuses: [200],
    });
    if (!check(response, { 'history returned 200': r => r.status === 200 })) return;

    const page = response.json() as Page;
    for (const item of page.items) seen.add(item.id);
    check(page, {
      'full page with a continuation': p => p.items.length === 50 && Boolean(p.nextCursor),
      'unique deliveries across pages': () => seen.size === (cursor ? 100 : 50),
      'list omits content': p => p.items.every(item => !('text' in item || 'html' in item || 'body' in item)),
    });
    cursor = page.nextCursor;
  }

  if (!__ENV.NGB_COMMUNICATIONS_ROWS) return;

  for (const [operation, search, expected] of [
    ['history.rare', 'TEST2000@', Number(__ENV.NGB_COMMUNICATIONS_ROWS) / 2000],
    ['history.broad', 'example.org', 50],
    ['history.missing', 'missing%_match', 0],
  ] as const) {
    const response = http.post('/api/communications/history/search', { search }, {
      tags: { operation },
      expectedStatuses: [200],
    });
    if (!check(response, { 'search returned 200': r => r.status === 200 })) return;

    const page = response.json() as Page;
    check(page, {
      'literal substring has expected cardinality': p => p.items.length === expected,
      'filtered list omits content': p => p.items.every(item => !('text' in item || 'html' in item || 'body' in item)),
    });
  }
}
