import test, { afterEach, beforeEach } from 'node:test';
import assert from 'node:assert/strict';
import { defaultHandleSummary } from '../../../ngb-performance-tests-framework/src/core/summary.ts';

beforeEach(() => {
  globalThis.__ENV = {
    NGB_BASE_URL: 'http://localhost',
    NGB_API_BASE_URL: 'http://localhost',
    NGB_VERTICAL: 'test',
    KEYCLOAK_TOKEN_URL: 'http://localhost/token',
    KEYCLOAK_TESTER_CLIENT_ID: 'test',
    KEYCLOAK_TESTER_CLIENT_SECRET: 'unused',
    NGB_TEST_USERNAME: 'test',
    NGB_TEST_PASSWORD: 'unused',
    NGB_K6_SUMMARY_EXPORT: 'summary.json',
  };
});

afterEach(() => {
  delete globalThis.__ENV;
});

test('short iterations contribute active VUs without counting the reserved pool', () => {
  const metrics = {
    iterations: { values: { count: 5 } },
    vus: { values: { max: 0 } },
    vus_max: { values: { max: 12 } },
    ngb_iteration_active_vus: { values: { max: 1 } },
  };
  const output = defaultHandleSummary({ metrics });
  const json = JSON.parse(output['summary.json']);

  assert.ok(output.stdout.includes('VUs: peak_active=1 peak_allocated=12'));
  assert.ok(output['summary.md'].includes('| Peak active VUs | 1 |'));
  assert.ok(output['summary.md'].includes('| Peak allocated VUs | 12 |'));
  assert.deepEqual(json.vuPeaks, { active: 1, allocated: 12 });
  assert.deepEqual(json.metrics, metrics);
});

test('the highest observed VU count wins even if one sampling source is absent', () => {
  const periodic = { vus: { values: { max: 4 } } };
  const atEntry = { ngb_iteration_active_vus: { values: { max: 3 } } };

  for (const metrics of [periodic, { ...periodic, ...atEntry }]) {
    const output = defaultHandleSummary({ metrics });
    assert.ok(output.stdout.includes('VUs: peak_active=4 peak_allocated=n/a'));
  }
  assert.ok(defaultHandleSummary({ metrics: atEntry }).stdout.includes('VUs: peak_active=3 '));
});

test('an old summary with completed iterations and no observed active VUs reports an unknown peak', () => {
  const output = defaultHandleSummary({
    metrics: {
      iterations: { values: { count: 7201 } },
      vus: { values: { max: 0 } },
      vus_max: { values: { max: 12 } },
    },
  });

  assert.ok(output.stdout.includes('VUs: peak_active=n/a peak_allocated=12'));
  assert.ok(output['summary.md'].includes('| Peak active VUs | n/a |'));
  assert.deepEqual(JSON.parse(output['summary.json']).vuPeaks, { active: null, allocated: 12 });
});

test('missing or empty operation samples do not imply zero failures', () => {
  const output = defaultHandleSummary({
    metrics: {
      http_req_failed: { values: { passes: 1, fails: 9, rate: 0.1 } },
      'http_req_duration{operation:send}': { values: { 'p(95)': 12 } },
      'http_req_failed{operation:send,status:403}': { values: { passes: 1, fails: 0, rate: 1 } },
      'http_req_duration{operation:preview}': { values: { 'p(95)': 8 } },
      'http_req_failed{operation:preview}': { values: { passes: 0, fails: 0, rate: 0 } },
    },
  });

  assert.match(output.stdout, /HTTP failures: rate=10\.00% failed=1/);
  assert.ok(output.stdout.includes('business failures: rate=n/a failed=n/a'));
  assert.ok(output['summary.md'].includes('| Business failed operations | n/a |'));
  assert.match(output.stdout, /send: fail_rate=n\/a failed=n\/a p95=12\.00ms/);
  assert.match(output.stdout, /preview: fail_rate=n\/a failed=n\/a p95=8\.00ms/);
  assert.ok(output['summary.md'].includes('| send | n/a | n/a | 12.00ms |'));
  assert.ok(output['summary.md'].includes('| preview | n/a | n/a | 8.00ms |'));
});

test('measured zero and nonzero failures are reported for the matching operation', () => {
  const output = defaultHandleSummary({
    metrics: {
      'http_req_duration{operation:send}': { values: { 'p(95)': 12 } },
      'http_req_failed{operation:send}': { values: { passes: 1, fails: 3, rate: 0.25 } },
      'http_req_duration{operation:preview}': { values: { 'p(95)': 8 } },
      'http_req_failed{operation:preview}': { values: { passes: 0, fails: 4, rate: 0 } },
    },
  });

  assert.ok(output.stdout.includes('HTTP failures: rate=n/a failed=n/a'));
  assert.ok(output['summary.md'].includes('| HTTP failure rate | n/a |'));
  assert.match(output.stdout, /send: fail_rate=25\.00% failed=1/);
  assert.match(output.stdout, /preview: fail_rate=0\.00% failed=0/);
  assert.ok(output['summary.md'].includes('| send | 1 | 25.00% |'));
  assert.ok(output['summary.md'].includes('| preview | 0 | 0.00% |'));
});
