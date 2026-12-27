"""Offline comparisons. Data quality failures must never look like a successful release."""
from array import array
from collections import defaultdict
from html import escape
import json
from pathlib import Path
import re
import sys

from stack import APP, HERE, MODES, write_json
from workload import fault_schedule

sys.path.insert(0, str(HERE.parent / 'analysis'))
from analyze import analyze_resources, analyze_samples, points, seconds, stats, timestamp
from compare import summarize
from observability import BUDGETS, analyze_pairs, change, counters_valid, summarize_changes


def read(path):
    return json.loads(path.read_text())


def steady_windows(summary, analysis):
    holds = analysis['holds']
    if holds:
        return {k: (v['startSeconds'], v['endSeconds']) for k, v in holds.items()}
    scenarios = summary['runConfiguration']['scenarios'].values()
    if scenarios and all(s['executor'] == 'constant-arrival-rate' for s in scenarios):
        end = min(seconds(s['duration']) for s in scenarios)
        return {'constant-arrival': (60, end - 60)} if end > 120 else {}
    return {}


def business_windows(samples, analysis, windows):
    origin = timestamp(analysis['startEstimateUtc'])
    buckets = {k: defaultdict(lambda: [0, 0, array('d')]) for k in windows}
    for metric, data, at in points(samples, {'ngb_business_operation_failed', 'ngb_business_operation_duration'}):
        for name, (start, end) in windows.items():
            if start <= at - origin < end:
                operation = data.get('tags', {}).get('operation', 'other')
                for key in ('all', operation):
                    values = buckets[name][key]
                    if metric.endswith('_duration'):
                        values[2].append(data['value'])
                    else:
                        values[int(bool(data['value']))] += 1
    result = {}
    for name, (start, end) in windows.items():
        operations = {}
        for key, (ok, errors, durations) in buckets[name].items():
            operations[key] = dict(stats(durations), successful=ok, errors=errors, perSecond=ok / (end - start))
        result[name] = {'from': start, 'to': end, 'operations': operations}
    return result


def verify_writes(samples, profile):
    if profile not in ('document-lifecycle', 'write-heavy', 'platform-mixed-capacity'):
        return []
    writes = 0
    posts = 0
    for metric, data, _ in points(samples, {'ngb_pm_lifecycle_branch', 'ngb_pm_posting_succeeded'}):
        tags = data.get('tags', {})
        if metric == 'ngb_pm_lifecycle_branch':
            if tags.get('branch') != 'write' and data['value']:
                return ['Lifecycle did not use its write fixture']
            writes += data['value']
        elif tags.get('postingMode') == 'fresh':
            posts += data['value']
    if not writes or (profile != 'document-lifecycle' and not posts):
        return ['Missing lifecycle writes or fresh postings']
    return []


def export_issues(arm, totals):
    issues = []
    metrics, traces, _ = MODES[arm]
    for signal, expected in [('metrics', metrics), ('traces', traces)]:
        if not expected:
            if any(key.endswith('/' + signal) and value['requests'] for key, value in totals.items()):
                issues.append('Unexpected ' + signal)
            continue
        for phase in (['healthy', 'slow', 'offline', 'recovery'] if arm == 'F' else ['healthy']):
            record = totals.get(phase + '/' + signal, {})
            if phase == 'offline':
                if not record.get('received') or not record.get('errors') or record.get('forwarded'):
                    issues.append('Missing outage evidence for ' + signal)
            elif not record.get('forwarded') or record.get('errors'):
                issues.append(f'Missing or failed {phase} export for {signal}')
    return issues


def fault_windows(spec, mode, phases, origin, holds, issues):
    if spec['arm'] not in ('B', 'E', 'F'):
        return {}
    # Compare exactly the same elapsed intervals in B, E and F. Allow for polling
    # jitter, OTLP buffering and the difference between k6 startup and first VU.
    schedule = fault_schedule(mode == 'quick', spec['profile'])
    end = max((stop for _, stop in holds.values()), default=0)
    bounds = [offset for offset, _ in schedule] + [end]
    windows = {}
    for index, (offset, phase) in enumerate(schedule):
        if spec['arm'] == 'F' and abs(phases.get(phase, 0) - origin - offset) > 4:
            issues.append('Missing or misaligned fault transition ' + phase)
        start = offset + 5
        stop = bounds[index + 1] - 5
        if start >= stop or not any(left <= start and stop <= right for left, right in holds.values()):
            issues.append('Fault outside steady load ' + phase)
        else:
            windows[phase] = (start, stop)
    return windows


def analyze_run(directory, spec, exit_code, mode):
    folder = directory / 'k6'
    summary = read(folder / 'summary.json')
    aggregate = summarize(summary)
    samples = folder / 'samples.json.gz'
    analysis = analyze_samples(samples, summary)
    resources = analyze_resources(folder / 'resources.jsonl', analysis['startEstimateUtc'])
    write_json(directory / 'analysis.json', analysis)
    write_json(directory / 'resources-analysis.json', resources)
    totals = read(directory / 'exports.json')
    issues = []
    errors = export_issues(spec['arm'], totals)
    errors.extend(verify_writes(samples, spec['profile']))
    if exit_code or aggregate['thresholdStatus'] != 'PASS':
        errors.append('k6 thresholds failed or unavailable')
    if not counters_valid(summary, aggregate):
        errors.append('Errors, drops or missing counters')
    if re.search(r'\b[1-9]\d* interrupted iterations', (folder / 'run.log').read_text()):
        errors.append('Interrupted iterations')
    if not analysis['summaryMatchesSamples'] or read(folder / 'run.json')['diagnosticErrorSamples']:
        issues.append('Incomplete diagnostics or inconsistent samples')
    windows = steady_windows(summary, analysis)
    if not windows or any(not w['windowObservedThroughEnd'] or w['stageAlignmentValid'] is False
                          for w in analysis['holds'].values()):
        issues.append('Missing or misaligned hold windows')
    phases = read(directory / 'phases.json')
    windows.update(fault_windows(spec, mode, phases, timestamp(analysis['startEstimateUtc']), windows, issues))
    operations = business_windows(samples, analysis, windows)
    if any(not w['operations'].get('all', {}).get('successful') for w in operations.values()):
        errors.append('No successful business operations in a window')
    elif mode == 'full' and any(w['operations']['all']['successful'] < 100 for w in operations.values()):
        issues.append('Fewer than 100 successful operations in a window')
    telemetry = [json.loads(line) for line in (directory / 'telemetry.jsonl').read_text().splitlines()]
    if any(b['at'] - a['at'] > 40 for a, b in zip(telemetry, telemetry[1:])):
        issues.append('Runtime sampling gap')
    if not resources['databaseSamples'] or not resources['k6']['samples'] or not resources['containers']:
        issues.append('Missing database, generator or Docker samples')
    runtime = {}
    for host in APP:
        readings = [row['dotnet'][host] for row in telemetry]
        runtime[host] = {k: readings[-1][k] - readings[0][k]
                         for k in ['allocatedBytes', 'gen0', 'gen1', 'gen2', 'cpuTicks']}
        runtime[host].update(peakRssBytes=max(v['rssBytes'] for v in readings),
                             peakManagedBytes=max(v['managedBytes'] for v in readings))
        runtime[host]['intervals'] = {}
        for phase in phases:
            samples_in_phase = [row['dotnet'][host] for row in telemetry if row['phase'] == phase]
            if samples_in_phase:
                runtime[host]['intervals'][phase] = dict(
                    samples=len(samples_in_phase), startRssBytes=samples_in_phase[0]['rssBytes'],
                    endRssBytes=samples_in_phase[-1]['rssBytes'],
                    peakRssBytes=max(value['rssBytes'] for value in samples_in_phase))
    return dict(spec, issues=issues, errors=errors, http=aggregate, windows=operations, runtime=runtime,
                dataset=read(directory / 'dataset.json'),
                fixture=read(directory / 'fixture.json') if (directory / 'fixture.json').exists() else None,
                exports=totals, diskGrowthKiB=telemetry[-1]['lgtmKiB'] - telemetry[0]['lgtmKiB'],
                resources=resources['containers'], generator=resources['k6'], phases=phases)


def window_changes(pairs, budget):
    groups = defaultdict(list)
    notes = []
    for old, new in pairs:
        for name, window in old['windows'].items():
            if name in ('slow', 'offline', 'recovery') and new['arm'] != 'F':
                continue
            after = new['windows'].get(name)
            if not after or (window['from'], window['to']) != (after['from'], after['to']):
                notes.append('Unmatched window ' + name)
                continue
            if window['operations'].keys() != after['operations'].keys():
                notes.append('Operation mix differs in ' + name)
            for operation, first in window['operations'].items():
                second = after['operations'].get(operation)
                if not second:
                    continue
                groups[name, operation].append({
                    'throughputLoss': change(first['perSecond'], second['perSecond'], -1),
                    'p95Growth': change(first['p95'], second['p95'], 1),
                    'p99Growth': change(first['p99'], second['p99'], 1),
                    'minSamples': min(first['count'], second['count']),
                })
    result = []
    for (name, operation), observations in groups.items():
        stats_by_metric = {key: summarize_changes([o[key] for o in observations if o[key] is not None])
                           for key in ['throughputLoss', 'p95Growth', 'p99Growth']}
        count = min(o['minSamples'] for o in observations)
        result.append(dict(window=name, operation=operation, pairs=len(observations), minSamples=count,
                           sufficientSamples=count >= 100 and len(observations) >= 3,
                           **stats_by_metric))
        if operation == 'all' and budget and len(observations) >= 3:
            for key in ('throughputLoss', 'p95Growth'):
                value = stats_by_metric[key]
                if any(o[key] is None for o in observations) or value['maximum'] - value['minimum'] >= budget:
                    notes.append(f'{name} {key} needs more samples')
                elif value['median'] > budget:
                    notes.append(f'{name} {key} exceeds {budget}%')
    return result, notes


def compare_runs(root, runs, profile, comparison):
    before, after = comparison.split('-')
    by_arm = {(r['round'], r['arm']): r for r in runs if r['profile'] == profile}
    matched = [(r, by_arm[i, after]) for (i, arm), r in by_arm.items() if arm == before and (i, after) in by_arm]
    if not matched:
        return None
    paths = [(root / r['path'] / 'k6/summary.json', root / s['path'] / 'k6/summary.json') for r, s in matched]
    issues = {root / r['path'] / 'k6/summary.json': r['errors'] + r['issues'] for r in runs}
    fixtures = {root / r['path'] / 'k6/summary.json': r['fixture'] for r in runs if r.get('fixture')}
    result = analyze_pairs(comparison, paths, issues, fixtures)
    result['profile'] = profile
    valid = []
    for pair, observation in zip(matched, result['observations']):
        observation['summaries'] = [str(Path(p).relative_to(root)) for p in observation['summaries']]
        if not observation['issues']:
            valid.append(pair)
    result['windows'], result['notes'] = window_changes(valid, BUDGETS[comparison])
    if result['budgetPercent'] and not result['requiresMorePairs']:
        for key in ('throughputLossPercent', 'p95GrowthPercent'):
            if result[key]['median'] > result['budgetPercent']:
                result['notes'].append(f"HTTP {key} exceeds {result['budgetPercent']}%")
    return result


def verdict(state, runs, comparisons):
    if len(runs) != len(state['plan']):
        return 'INCOMPLETE'
    if any(r['errors'] for r in runs):
        return 'FAIL'
    if any(r['issues'] for r in runs) or any(c['comparablePairs'] != state['rounds'] for c in comparisons):
        return 'INCONCLUSIVE'
    if len(comparisons) != len({r['profile'] for r in runs}) * len(BUDGETS):
        return 'INCONCLUSIVE'
    if state['mode'] == 'quick':
        return 'QUICK'
    if any(c['requiresMorePairs'] for c in comparisons):
        return 'INCONCLUSIVE'
    if any('exceeds' in note for c in comparisons for note in c['notes']):
        return 'FAIL'
    if any(c['notes'] or not c['windows'] for c in comparisons):
        return 'INCONCLUSIVE'
    return 'REVIEW'


def percent(value):
    return f"{value['median']:.2f}% [{value['minimum']:.2f}, {value['maximum']:.2f}]" if value else '—'


def html_report(state, status, runs, comparisons):
    rows = []
    window_rows = []
    for c in comparisons:
        pair_issues = sorted({issue for item in c['observations'] for issue in item['issues']})
        notes = c['notes'] + pair_issues
        rows.append(f"""<tr><td>{escape(c['profile'])}</td><td>{c['mode']}</td>
          <td>{c['comparablePairs']}</td><td>{percent(c['throughputLossPercent'])}</td>
          <td>{percent(c['p95GrowthPercent'])}</td><td>{c['budgetPercent'] or '—'}</td>
          <td>{escape(', '.join(notes)) or ('Repeat' if c['requiresMorePairs'] else 'Review')}</td></tr>""")
        for item in c['windows']:
            if item['operation'] == 'all':
                window_rows.append(f"""<tr><td>{escape(c['profile'])}</td><td>{c['mode']}</td>
                  <td>{escape(item['window'])}</td><td>{item['minSamples']}</td>
                  <td>{percent(item['throughputLoss'])}</td><td>{percent(item['p95Growth'])}</td>
                  <td>{percent(item['p99Growth'])}</td></tr>""")
    records = []
    for run in runs:
        path = escape(run['path'])
        notes = escape(', '.join(run['errors'] + run['issues']))
        records.append(f"""<tr><td><a href="{path}/result.json">{escape(run['id'])}</a></td>
          <td>{run['http']['httpRps']}</td><td>{run['http']['httpP95Ms']}</td>
          <td><a href="{path}/k6/run.json">Run</a> · <a href="{path}/analysis.json">Windows</a> ·
          <a href="{path}/resources-analysis.json">Resources</a> · <a href="{path}/exports.json">OTLP</a> ·
          <a href="{path}/dataset.json">Seed</a> · <a href="{path}/telemetry.jsonl">Runtime</a></td>
          <td>{notes}</td></tr>""")
    return f"""<!doctype html><html lang="en"><meta charset="utf-8"><title>PM observability benchmark</title>
<style>body{{font:15px system-ui;margin:4%;color:#162e42}}table{{border-collapse:collapse;width:100%}}
th,td{{padding:.6em;text-align:left;border-bottom:1px solid #ccd6df}}th{{background:#eaf3f7}}
a{{color:#046898}}tr:nth-child(even){{background:#f7f9fa}}</style>
<h1>PM observability · {status}</h1><p>{escape(state['id'])} · {len(runs)} of {len(state['plan'])} runs</p>
<p>Fresh synthetic PM seed per run. Check data equivalence, stable windows, P99, generation limits,
memory growth and automatic recovery. Quick results are exploratory. Release acceptance requires review.</p>
<a href="report.json">All measurements and pair warnings</a> · <a href="state.json">Settings and revisions</a>
<h2>HTTP medians and ranges</h2>
<table><tr><th>Profile</th><th>Pair</th><th>Valid</th><th>Throughput loss</th>
<th>P95 growth</th><th>Budget %</th><th>Business windows</th></tr>{''.join(rows)}</table>
<h2>Business operations by steady window</h2>
<p>Review the individual operations in report.json. Fixed arrival rates can mask capacity limits.</p>
<table><tr><th>Profile</th><th>Pair</th><th>Window</th><th>Min samples</th>
<th>Throughput loss</th><th>P95 growth</th><th>P99 growth</th></tr>{''.join(window_rows)}</table>
<h2>Measurements</h2><table><tr><th>Run</th><th>HTTP/s</th><th>P95 ms</th>
<th>Evidence</th><th>Issues</th></tr>{''.join(records)}</table></html>"""


def report(root, state):
    runs = [dict(read(root / entry['path'] / 'result.json'), path=entry['path'])
            for entry in state['completed'].values()]
    profiles = list(dict.fromkeys(run['profile'] for run in runs))
    comparisons = [c for p in profiles for name in BUDGETS if (c := compare_runs(root, runs, p, name))]
    status = verdict(state, runs, comparisons)
    write_json(root / 'report.json', dict(id=state['id'], status=status, runs=runs, comparisons=comparisons))
    (root / 'report.html').write_text(html_report(state, status, runs, comparisons))
    return status
