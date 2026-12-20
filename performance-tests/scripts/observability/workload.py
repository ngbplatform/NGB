"""Launch only the repository's PM k6 scenarios against the current private stack."""
from datetime import date, timedelta
import json
import os
import signal
import subprocess
import time
from urllib.parse import urlencode, urlsplit
from uuid import UUID

from stack import APP, ENV, HERE, PERF, check_ownership, container_stats, digest, execute, stage, write_json

READ = 'platform-read-capacity'
PROFILES = [READ, 'platform-mixed-capacity', 'write-heavy', 'platform-reporting', 'document-lifecycle']
GC_FIELDS = ['unixMs', 'allocatedBytes', 'managedBytes', 'gen0', 'gen1', 'gen2', 'rssBytes', 'cpuTicks']


def periods(today):
    start = today.replace(day=1)
    previous = start - timedelta(days=1)
    year = start.replace(year=start.year - 1)
    long_start = (year + timedelta(days=32)).replace(day=1)
    result = {}
    for prefix, first, last, period in [
        ('', start, today, start),
        ('CLOSED_', previous.replace(day=1), previous, previous.replace(day=1)),
        ('LONG_', long_start, today, start),
    ]:
        for key, value in [('FROM', first), ('TO', last), ('AS_OF', last), ('PERIOD', period)]:
            result[f'NGB_PERF_{prefix}{key}_UTC'] = value.isoformat()
    return result


def inputs(state, settings, profile, containers):
    ports = state['ports']
    api = f"https://127.0.0.1:{ports['api']}"
    auth = f"http://pm-keycloak.localhost:{ports['keycloak']}/realms/{settings['KEYCLOAK_REALM']}"
    env = {
        'NGB_BASE_URL': api, 'NGB_API_BASE_URL': api, 'NGB_VERTICAL': 'property-management',
        'KEYCLOAK_TOKEN_URL': auth + '/protocol/openid-connect/token',
        'KEYCLOAK_TESTER_CLIENT_ID': settings['KEYCLOAK_TESTER_CLIENT_ID'],
        'KEYCLOAK_TESTER_CLIENT_SECRET': settings['KEYCLOAK_TESTER_CLIENT_SECRET'],
        'NGB_TEST_USERNAME': settings['KEYCLOAK_DEMO_ADMIN_USERNAME'],
        'NGB_TEST_PASSWORD': settings['KEYCLOAK_DEMO_ADMIN_PASSWORD'],
        'NGB_K6_HOST_ALIASES': 'pm-keycloak.localhost=127.0.0.1', 'NGB_K6_INSECURE_SKIP_TLS_VERIFY': 'true',
        'NGB_PERF_DELETE_CREATED_DRAFTS': 'true', 'NGB_PERF_ENABLE_PERIOD_CLOSE': 'false',
        'NGB_DIAGNOSTICS_API_CONTAINER': containers['api'], 'NGB_DIAGNOSTICS_DB_CONTAINER': containers['postgres'],
        **periods(date.fromisoformat(state['seed']['PM_DEMO_SEED_TO'])),
    }
    if state['mode'] == 'quick':
        env.update(NGB_CAPACITY_VUS='2', NGB_CAPACITY_RAMP_DURATION='10s',
                   NGB_CAPACITY_HOLD_DURATION='90s', NGB_CAPACITY_RAMP_DOWN_DURATION='5s')
    if profile == 'write-heavy':
        env['NGB_PM_WRITE_HEAVY_DURATION'] = '30m'
    database = dict(PGHOST='127.0.0.1', PGPORT=ports['postgres'], PGDATABASE=settings['PM_DB_NAME'],
                    PGUSER=settings['POSTGRES_ADMIN_USER'], PGPASSWORD=settings['POSTGRES_ADMIN_PASSWORD'])
    return env, database


def save_env(path, values):
    if any('\n' in str(v) or '\r' in str(v) for v in values.values()):
        raise ValueError('Unexpected multiline benchmark setting.')
    path.write_text(''.join(f'{key}={value}\n' for key, value in values.items()))
    path.chmod(0o600)


def posting_template(env):
    # Each fresh database assigns new UUIDs. Resolve the seeded posting template
    # using the same private API and user as the workload. Keep secrets off argv.
    form = urlencode(dict(grant_type='password', username=env['NGB_TEST_USERNAME'],
                          password=env['NGB_TEST_PASSWORD'], client_id=env['KEYCLOAK_TESTER_CLIENT_ID'],
                          client_secret=env['KEYCLOAK_TESTER_CLIENT_SECRET']))
    curl = ['curl', '--disable', '--noproxy', '*', '-kfSs', '--max-time', '15']
    port = urlsplit(env['KEYCLOAK_TOKEN_URL']).port
    response = execute(*curl, '--resolve', f'pm-keycloak.localhost:{port}:127.0.0.1',
                       '--data-binary', '@-', env['KEYCLOAK_TOKEN_URL'], data=form)
    header = 'Authorization: Bearer ' + json.loads(response)['access_token'] + '\n'
    url = env['NGB_API_BASE_URL'] + '/api/documents/pm.rent_charge'
    page = json.loads(execute(*curl, '--header', '@-', url + '?offset=0&limit=1', data=header))
    if not page.get('items'):
        raise RuntimeError('No synthetic rent charge is available for posting.')
    identifier = str(UUID(page['items'][0]['id']))
    document = json.loads(execute(*curl, '--header', '@-', url + '/' + identifier, data=header))
    fields = document['payload']['fields']
    if not fields.get('lease_id'):
        raise RuntimeError('Seeded rent charge is missing the lease reference.')
    fingerprint = digest({key: fields[key] for key in ('period_from_utc', 'period_to_utc', 'due_on_utc', 'amount')})
    return {'id': identifier, 'fingerprint': fingerprint}


def fault_schedule(quick, profile):
    # Keep slow, offline and recovery intervals within a single steady load level.
    if quick:
        return [(15, 'slow'), (40, 'offline'), (65, 'recovery')]
    if profile.endswith('-capacity'):
        return [(3030, 'slow'), (3190, 'offline'), (3350, 'recovery')]
    if profile == 'write-heavy':
        return [(300, 'slow'), (720, 'offline'), (1140, 'recovery')]
    return [(50, 'slow'), (110, 'offline'), (170, 'recovery')]


def sample(project, control, phase, directory):
    at = time.time()
    relay = json.loads((control / 'stats.json').read_text())
    if abs(at - relay['at'] / 1000) > 15:
        raise RuntimeError('OTLP relay stopped sampling.')
    dotnet = {}
    for name in APP:
        values = execute('docker', 'exec', project + '-' + name, 'cat', '/tmp/ngb-gc.json', timeout=15)
        dotnet[name] = dict(zip(GC_FIELDS, json.loads(values), strict=True))
        if abs(at - dotnet[name]['unixMs'] / 1000) > 25:
            raise RuntimeError(f'Missing GC samples for {name}.')
    disk = execute('docker', 'exec', project + '-grafana', 'du', '-sk', '/data', timeout=30)
    data = {'at': at, 'phase': phase, 'relay': relay, 'dotnet': dotnet, 'lgtmKiB': int(disk.split()[0]),
            'containers': container_stats(project, ['grafana', 'receiver', 'backgroundjobs', 'watchdog'])}
    with (directory / 'telemetry.jsonl').open('a') as out:
        out.write(json.dumps(data) + '\n')
    return relay['totals']


def run_load(folder, directory, state, spec, stack):
    project, settings, counts, containers = stack
    env, database = inputs(state, settings, spec['profile'], containers)
    fixture = None
    if spec['profile'] in ('platform-mixed-capacity', 'write-heavy'):
        fixture = posting_template(env)
        env['NGB_PM_FIXTURE_RENT_CHARGE_ID'] = fixture['id']
        write_json(directory / 'fixture.json', fixture)
    identity = 'seed-' + digest([state['seed'], counts] + ([fixture['fingerprint']] if fixture else []))[:24]
    control = folder / 'control'
    workload = folder / 'workload.env'
    db = folder / 'database.env'
    save_env(workload, env)
    save_env(db, database)
    stage(control, 'warmup')
    for _ in range(5):
        execute('curl', '--noproxy', '*', '-kfSs', '-o', os.devnull, env['NGB_API_BASE_URL'] + '/health', timeout=10)
        time.sleep(2)
    sample(project, control, 'warmup', directory)
    for name, cid in containers.items():
        check_ownership(project, name, cid)
    schedule = fault_schedule(state['mode'] == 'quick', spec['profile']) if spec['arm'] == 'F' else []
    phase = 'healthy'
    stage(control, phase)
    result = directory / 'k6'
    phases = {}
    command = ['node', str(HERE / 'workload.mjs'), spec['profile'], str(workload), str(db), identity, str(result)]
    with (directory / 'diagnostics.log').open('w') as log:
        print('  k6 log:', log.name)
        child = subprocess.Popen(command, cwd=PERF, env=ENV, stdout=log, stderr=subprocess.STDOUT,
                                 start_new_session=True)
        try:
            deadline = time.monotonic() + 90 * 60
            next_sample = 0
            next_progress = time.monotonic() + 300
            while child.poll() is None:
                if time.monotonic() > deadline:
                    raise RuntimeError('k6 did not finish within the benchmark time limit.')
                if not phases and (result / 'run.json').exists():
                    run = json.loads((result / 'run.json').read_text())
                    if run['status'] == 'running':
                        phases[phase] = time.time()
                if phases:
                    if schedule and time.time() - phases['healthy'] >= schedule[0][0]:
                        _, phase = schedule.pop(0)
                        stage(control, phase)
                        print('  OTLP:', phase)
                        phases[phase] = time.time()
                        next_sample = 0
                    if time.monotonic() >= next_sample:
                        next_sample = time.monotonic() + 15
                        sample(project, control, phase, directory)
                    if time.monotonic() >= next_progress:
                        next_progress += 300
                        print(f"  k6 active for {(time.time() - phases['healthy']) / 60:.1f} minutes")
                time.sleep(0.5)
        finally:
            if child.poll() is None:
                child.send_signal(signal.SIGTERM)
                try:
                    child.wait(timeout=25)
                except subprocess.TimeoutExpired:
                    os.killpg(child.pid, signal.SIGKILL)
                    child.wait()
            write_json(directory / 'phases.json', phases)
    if child.returncode not in (0, 99):
        raise RuntimeError(f'Diagnostics exited with {child.returncode}. See {log.name}')
    time.sleep(6)
    totals = sample(project, control, phase, directory)
    write_json(directory / 'exports.json', totals)
    return child.returncode
