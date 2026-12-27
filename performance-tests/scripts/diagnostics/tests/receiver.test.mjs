import assert from 'node:assert/strict';
import test from 'node:test';
import { countSignals } from '../../observability/receiver.mjs';
import { workloadEnvironment } from '../config.mjs';

function field(number, ...children) {
  const body = Buffer.concat(children);
  return Buffer.concat([Buffer.from([number * 8 + 2, body.length]), body]);
}

test('OTLP counts individual spans and metric points across scopes', () => {
  const spans = field(1, field(2, field(2), field(2)), field(2, field(2)));
  assert.equal(countSignals(spans, 'traces'), 3);
  const gauge = field(2, field(5, field(1), field(1)));
  const histogram = field(2, field(9, field(1)));
  assert.equal(countSignals(field(1, field(2, gauge, histogram)), 'metrics'), 3);
  assert.equal(countSignals(field(1, field(1)), 'metrics'), 0);
  assert.throws(() => countSignals(spans.subarray(0, -1), 'traces'), /Short/);
  assert.throws(() => countSignals(Buffer.from([128]), 'metrics'), /Invalid/);
});

test('benchmark write gates are explicit for all five profiles', () => {
  for (const profile of ['platform-read-capacity', 'platform-reporting']) {
    const env = workloadEnvironment(profile, { NGB_PERF_ENABLE_WRITES: 'true' });
    assert.equal(env.NGB_PERF_ENABLE_WRITES, 'false');
    assert.equal(env.NGB_PERF_ENABLE_POSTING, 'false');
  }
  for (const profile of ['platform-mixed-capacity', 'write-heavy', 'document-lifecycle']) {
    const env = workloadEnvironment(profile, {});
    assert.equal(env.NGB_PERF_ENABLE_WRITES, 'true');
    assert.equal(env.NGB_PERF_ENABLE_POSTING, 'true');
    assert.equal(env.NGB_PERF_ENABLE_PERIOD_CLOSE, 'false');
    assert.equal(env.NGB_PM_POSTING_MODE, 'fresh');
  }
});
