#!/usr/bin/env python3
"""Summarize paired k6 comparisons. Human review of stable windows is still required."""
import argparse
import json
from math import isfinite
from pathlib import Path
from statistics import median

from compare import compare, read_manifest


BUDGETS = {'A-B': 2, 'B-C': 3, 'B-D': 5, 'B-E': 10, 'B-F': None, 'E-F': None}


def change(before, after, direction):
    if any(not isinstance(value, (float, int)) or not isfinite(value) or value <= 0
           for value in (before, after)):
        return None
    return direction * (after / before - 1) * 100


def summarize_changes(changes):
    if not changes:
        return None
    return {'median': median(changes), 'minimum': min(changes), 'maximum': max(changes)}


def counters_valid(summary, run):
    if any(run[key] != 0 for key in ('httpErrors', 'businessErrors', 'failedChecks')):
        return False
    if 'dropped_iterations' in summary['metrics']:
        return run['drops'] == 0
    # Closed VU workloads do not schedule arrivals. Keep the missing count null.
    scenarios = (summary.get('runConfiguration') or {}).get('scenarios', {})
    return bool(scenarios) and all(s.get('executor') in ('ramping-vus', 'constant-vus')
                                   for s in scenarios.values())


def analyze_pairs(mode, pairs, run_issues=None, fixtures=None):
    if mode not in BUDGETS:
        raise ValueError('Unsupported mode comparison')
    run_ids = set()
    observations = []
    throughput = []
    latency = []
    operations = {}
    for baseline, candidate in pairs:
        paths = [Path(baseline), Path(candidate)]
        if paths[0].resolve() == paths[1].resolve() or any(path.resolve() in run_ids for path in paths):
            raise ValueError('A run cannot be reused as an independent observation')
        run_ids.update(path.resolve() for path in paths)
        manifests = [read_manifest(path) for path in paths]
        issues = []
        for path, manifest in zip(paths, manifests):
            if fixtures and path in fixtures:
                fixture = fixtures[path]
                key = 'NGB_PM_FIXTURE_RENT_CHARGE_ID'
                if not manifest or manifest.get('settings', {}).get(key) != fixture['id']:
                    issues.append('Unverified posting template')
                else:
                    # Compare the seeded business fields. Preserve raw UUIDs in the files.
                    manifest['settings'][key] = fixture['fingerprint']
        summaries = [json.loads(path.read_text()) for path in paths]
        result = compare(*summaries, *manifests)
        before, after = result['old'], result['new']
        loss = change(before['httpRps'], after['httpRps'], -1)
        growth = change(before['httpP95Ms'], after['httpP95Ms'], 1)
        if run_issues:
            for path in paths:
                issues.extend(run_issues.get(path, []))
        if result['runConfigurationMatch'] is not True or result['manifestSettingsMatch'] is not True:
            issues.append('Missing or inconsistent workload metadata')
        datasets = result['datasetIds']
        if not all(datasets) or datasets[0] != datasets[1] or any(
                marker in str(datasets[0]).lower() for marker in ('unknown', 'not-restored', 'unrestored')):
            issues.append('Unverified dataset')
        if loss is None or growth is None:
            issues.append('Missing or nonpositive measurements')
        for summary, run in zip(summaries, (before, after)):
            if not counters_valid(summary, run):
                issues.append('Errors, drops or missing counters')
            if run['thresholdStatus'] != 'PASS':
                issues.append('Thresholds unsuccessful or unavailable')
        if not issues:
            throughput.append(loss)
            latency.append(growth)
            for operation in result['operationP95Changes']:
                operations.setdefault(operation['metric'], []).append(operation['changePercent'])
        observations.append({
            'summaries': [str(path) for path in paths],
            'issues': sorted(set(issues)),
            'throughputLossPercent': loss,
            'p95GrowthPercent': growth,
            'comparison': result,
        })
    limit = BUDGETS[mode]
    return {
        'mode': mode,
        'budgetPercent': limit,
        'comparablePairs': len(throughput),
        'requiresMorePairs': len(throughput) < 3 or (
            limit is not None and any(max(values) - min(values) >= limit for values in (throughput, latency))),
        'throughputLossPercent': summarize_changes(throughput),
        'p95GrowthPercent': summarize_changes(latency),
        'operationP95GrowthPercent': {key: summarize_changes(values) for key, values in operations.items()},
        'observations': observations,
        'review': 'Verify stable windows, sample counts, restoration, resource limits, errors and generator saturation.',
    }


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('mode', choices=BUDGETS)
    parser.add_argument('--pair', action='append', nargs=2, required=True, metavar=('BASELINE', 'CANDIDATE'))
    args = parser.parse_args()
    print(json.dumps(analyze_pairs(args.mode, args.pair), indent=2, allow_nan=False))
