import { check, fail } from 'k6';
import execution from 'k6/execution';
import { Counter } from 'k6/metrics';

import type { NgbHttpClient } from '../../../ngb-performance-tests-framework/src/core/httpClient.ts';
import { defaultHandleSummary, withSummaryTrendStats } from '../../../ngb-performance-tests-framework/src/core/summary.ts';
import { getNgbScenarioContext, setupNgbAccessToken } from '../../../ngb-performance-tests-framework/src/scenarios/scenarioBuilder.ts';
import type { NgbAuthSetupData } from '../../../ngb-performance-tests-framework/src/scenarios/scenarioTypes.ts';

type Recipient = { recipientId: string; address: string; subject: string; message: string };
type Prepared = { version: string; recipients: Recipient[] };
type Preview = { confirmation: string; files: { id: string }[] };
type Receipt = { deliveryIds: string[]; operationId: string };

const profile = __ENV.NGB_COMMUNICATIONS_PROFILE ?? '';
const queued = new Counter('communications_queued');
const statements = new Counter('communications_statements');
const root = '/api/communications';
const common = { timeUnit: '1s', preAllocatedVUs: 12, maxVUs: 48, gracefulStop: '45s' };

// Request both tagged metrics so the operation breakdown can report measured failures.
const latencyByOperation = {
  'communications.prepare': ['p(95)<1000', 'p(99)<2500'],
  'communications.preview': ['p(95)<1500', 'p(99)<3000'],
  'communications.send': ['p(95)<1500', 'p(99)<3000'],
  'communications.generate': ['p(95)<3000', 'p(99)<6000'],
  'communications.download': [],
  'communications.replay': [],
  'communications.history': ['p(95)<1000', 'p(99)<2000'],
  'platform.work_center.summary': ['p(95)<1000', 'p(99)<2000'],
};

export const options = withSummaryTrendStats({
  scenarios: {
    communications: profile === 'stress' ? {
      ...common,
      executor: 'ramping-arrival-rate',
      startRate: 2,
      stages: [
        { duration: '2m', target: 4 },
        { duration: '3m', target: 8 },
        { duration: '3m', target: 12 },
        { duration: '2m', target: 12 },
        { duration: '2m', target: 2 },
      ],
    } : {
      ...common,
      executor: 'constant-arrival-rate',
      duration: profile === 'soak' ? '1h' : '5m',
      rate: profile === 'soak' ? 2 : 4,
    },
  },
  thresholds: {
    checks: ['rate==1'],
    http_req_failed: ['rate==0'],
    dropped_iterations: ['count==0'],
    communications_queued: ['count>0'],
    communications_statements: ['count>0'],
    ...Object.fromEntries(Object.entries(latencyByOperation).flatMap(([operation, limits]) => [
      [`http_req_duration{operation:${operation}}`, limits],
      [`http_req_failed{operation:${operation}}`, ['rate==0']],
    ])),
  },
  maxRedirects: 0,
});

export function setup(): NgbAuthSetupData {
  if (!['load', 'stress', 'soak'].includes(profile)
    || !/^http:\/\/127\.0\.0\.1:\d+$/.test(__ENV.NGB_API_BASE_URL ?? '')
    || !/^http:\/\/(localhost|127\.0\.0\.1):\d+\/realms\/ngb-pm-tests\/protocol\/openid-connect\/token$/.test(__ENV.KEYCLOAK_TOKEN_URL ?? '')
    || __ENV.NGB_PERF_ENABLE_WRITES !== 'true'
    || !__ENV.NGB_COMMUNICATIONS_LEASE || !__ENV.NGB_COMMUNICATIONS_TYPE) {
    fail('Use the isolated Communications host with its disposable PM and Keycloak fixtures.');
  }
  return setupNgbAccessToken();
}

function post<T>(http: NgbHttpClient, path: string, operation: string, body: unknown, status = 200): T {
  const response = http.post(root + path, body, {
    tags: { area: 'communications', operation: 'communications.' + operation },
    expectedStatuses: [status],
  });
  if (response.status !== status) fail('Unexpected response for ' + operation);
  return response.json() as T;
}

export default function mixed(data: NgbAuthSetupData): void {
  const { http, workCenter } = getNgbScenarioContext(data);
  const index = execution.scenario.iterationInTest;
  const statement = index % 5 === 0;
  const target = { kind: 'Document', typeCode: __ENV.NGB_COMMUNICATIONS_TYPE, id: __ENV.NGB_COMMUNICATIONS_LEASE };
  const scenario = statement
    ? { target, definition: 'pm.tenant_statement', from: '2026-02-01', to: '2026-06-30' }
    : { target, definition: 'pm.payment_reminder' };
  const prepared = post<Prepared>(http, '/prepare', 'prepare', scenario);
  const recipient = prepared.recipients[0];
  if (!recipient || prepared.recipients.length !== 1 || recipient.address !== 'tenant@example.org') {
    check(false, { 'one synthetic recipient': ok => ok });
    fail('Unexpected PM recipient.');
  }

  const { recipientId, subject, message } = recipient;
  const file = statement ? post<{ id: string; size: number }>(http, '/attachments/generate', 'generate', scenario) : null;
  if (file) {
    const response = http.get(root + '/attachments/' + file.id + '/download', {
      tags: { operation: 'communications.download' },
      expectedStatuses: [200],
    });
    check(response, { 'downloadable XLSX': r => r.status === 200 && file.size > 0 && String(r.body).startsWith('PK') });
  }

  const request = {
    scenario,
    version: prepared.version,
    recipients: [{ recipientId, subject, message }],
    attachments: [],
    generatedFileId: file?.id ?? null,
  };
  const preview = post<Preview>(http, '/preview', 'preview', request);
  check(preview, {
    'only confirmed files': p => file ? p.files.length === 1 && p.files[0]?.id === file.id : p.files.length === 0,
    'private memo omitted': () => !message.includes('PRIVATE-MEMO-1842'),
  });
  const command = { request, confirmation: preview.confirmation, requestId: crypto.randomUUID() };
  const receipt = post<Receipt>(http, '/send', 'send', command, 202);
  const id = receipt.deliveryIds[0];
  check(receipt, { 'one queued delivery': r => Boolean(id) && r.deliveryIds.length === 1 });

  if (index % 10 === 1) {
    const replay = post<Receipt>(http, '/send', 'replay', command, 202);
    check(replay, { 'replay returns the original receipt': r => r.operationId === receipt.operationId && r.deliveryIds[0] === id });
  }

  const page = post<{ items: { id: string }[] }>(http, '/history/search', 'history', { target });
  check(page, { 'non-empty bounded history': p => p.items.length > 0 && p.items.length <= 50 });
  const summary = workCenter.getSummary();
  check(summary, { 'work center available': r => r.status === 200 });
  queued.add(1);
  if (statement) statements.add(1);
}

export function handleSummary(data: unknown): Record<string, string> {
  return defaultHandleSummary(data);
}
