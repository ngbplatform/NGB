"""Run a reproducible PM benchmark independently of release certification."""
import argparse
from datetime import datetime, timezone
import fcntl
import hashlib
import json
import os
from pathlib import Path
import re
import secrets
import shutil
import signal
import subprocess
import sys
import tempfile

from stack import (BASE, MODES, PERF, PORTS, ROOT, allocate_ports, application, compose, compose_inputs,
                   execute, prepare_files, provision_images, revision, seed_parameters,
                   source_files, write_json)
from workload import PROFILES, READ, run_load

OUTPUT = PERF / 'artifacts/observability'


def parse(args):
    parser = argparse.ArgumentParser(prog='run-observability-performance.sh', description=__doc__)
    group = parser.add_mutually_exclusive_group(required=True)
    for mode, help_text in [('check', 'validate prerequisites and Compose without creating a stack'),
                            ('quick', 'one A–F read-only load series on synthetic PM data'),
                            ('full', 'five profiles, including writes to disposable PM volumes')]:
        group.add_argument('--' + mode, action='store_const', dest='mode', const=mode, help=help_text)
    parser.add_argument('--resume', metavar='RUN_ID', help='continue a series with the same inputs')
    parser.add_argument('--pairs', type=int, help='full rounds per profile, minimum 3 (default 3)')
    options = parser.parse_args(args)
    if options.pairs is not None and (options.mode != 'full' or options.pairs < 3):
        parser.error('--pairs is for --full and must be at least three')
    if options.resume is not None:
        pattern = options.mode + r'-\d{8}T\d{6}Z-[a-f0-9]{8}'
        if options.mode == 'check' or not re.fullmatch(pattern, options.resume):
            parser.error('expected a run ID matching the requested mode')
    return options


def plan(mode, rounds):
    arms = list(MODES)
    for profile in ([READ] if mode == 'quick' else PROFILES):
        for index in range(rounds):
            for arm in (arms if index % 2 == 0 else reversed(arms)):
                yield {'id': f'{profile}-{index + 1:02}-{arm}', 'profile': profile, 'round': index + 1, 'arm': arm}


def prerequisites(files):
    if sys.version_info < (3, 10):
        raise RuntimeError('Python 3.10+ required.')
    for name in ('docker', 'k6', 'dotnet', 'node', 'git', 'openssl', 'curl', 'tar', 'ps'):
        if not shutil.which(name):
            raise RuntimeError(f'{name} is required.')
    tools = dict(node=execute('node', '--version'), k6=execute('k6', 'version'),
                 compose=execute('docker', 'compose', 'version'), sdk=execute('dotnet', '--version'),
                 python=sys.version.split()[0])
    if tuple(map(int, tools['node'].lstrip('v').split('.')[:2])) < (22, 13):
        raise RuntimeError('Node.js 22.13+ required.')
    if not tools['sdk'].startswith('10.'):
        raise RuntimeError('Select the .NET 10 SDK.')
    try:
        execute('node', '--input-type=module', '-e', "import './scripts/diagnostics/run.mjs'; import 'pg'", cwd=PERF)
    except RuntimeError as error:
        raise RuntimeError('Cannot load the diagnostics tools. Run npm ci --prefix performance-tests.') from error
    endpoint = os.environ.get('DOCKER_HOST') or execute(
        'docker', 'context', 'inspect', '--format', '{{.Endpoints.docker.Host}}')
    if not endpoint.startswith('unix://'):
        raise RuntimeError('A local Docker socket is required.')
    try:
        tools['docker'] = execute('docker', 'info', '--format', '{{.ServerVersion}} {{.NCPU}} {{.MemTotal}}')
    except RuntimeError as error:
        raise RuntimeError('Docker is unavailable. Start the local Docker engine.') from error
    for profile in PROFILES:
        if not (PERF / 'ngb-property-management-perf/src/tests' / (profile + '.ts')).is_file():
            raise RuntimeError(f'Missing PM profile {profile}.')
    if '3.6.0' not in (ROOT / 'Directory.Build.props').read_text():
        raise RuntimeError('Expected the 3.6.0 candidate.')
    try:
        baseline = execute('git', 'rev-parse', '--verify', BASE + '^{commit}')
    except RuntimeError as error:
        raise RuntimeError(f'Baseline tag {BASE} is required locally.') from error
    keys = {'base': baseline,
            'current': revision(f for f in files if f.parts[0] != 'performance-tests' and f.name != 'run-observability-performance.sh')}
    return {'keys': keys, 'head': execute('git', 'rev-parse', 'HEAD'), 'tools': tools,
            'source': revision(files), 'settings': file_hash(ROOT / '.env.pm')}


def check(state):
    with tempfile.TemporaryDirectory(prefix='ngb-obs-check-') as tmp:
        for mode in MODES:
            project, settings, config = compose_inputs(Path(tmp), state['seed'], state['ports'], state['keys'], mode)
            if int(settings['POSTGRES_IMAGE_TAG'].split('.')[0]) < 17:
                raise RuntimeError('The diagnostic monitor requires PostgreSQL 17+.')
            compose(project, config, 'config', '--quiet')
    print('PM Compose A–F validated. No containers created and no load generated.')
    print('Baseline', state['keys']['base'], 'candidate source', state['keys']['current'])
    print(json.dumps(state['tools']))
    print(f"Free space for results: {shutil.disk_usage(PERF).free / 2 ** 30:.1f} GiB")
    print(f"Quick: 6 runs (10m30s load). Full: {len(list(plan('full', 3)))} runs (51h load).")
    print('Allow extra time for builds, fresh synthetic data, warmup, cleanup and analysis.')


def verify_checkpoint(root, name, checkpoint):
    folder = root / checkpoint['path']
    if (not re.fullmatch(r'runs/' + re.escape(name) + r'-[a-f0-9]{8}', checkpoint['path'])
            or folder.resolve().parent != root.resolve() / 'runs'):
        raise RuntimeError('Invalid checkpoint path.')
    if 'result.json' not in checkpoint['hashes']:
        raise RuntimeError('Incomplete checkpoint.')
    for filename, expected in checkpoint['hashes'].items():
        path = (folder / filename).resolve()
        if not path.is_relative_to(folder.resolve()) or file_hash(path) != expected:
            raise RuntimeError('Saved evidence changed. Start a new series.')


def file_hash(path):
    sha = hashlib.sha256()
    with path.open('rb') as source:
        for block in iter(lambda: source.read(1 << 20), b''):
            sha.update(block)
    return sha.hexdigest()


def check_inputs(state):
    if (revision(source_files()) != state['source'] or file_hash(ROOT / '.env.pm') != state['settings']
            or execute('git', 'rev-parse', 'HEAD') != state['head']):
        raise RuntimeError('Sources changed during measurement. Refusing to mix revisions.')


def run(options):
    files = list(source_files())
    inputs = prerequisites(files)
    now = datetime.now(timezone.utc)
    if options.mode == 'check':
        check(dict(inputs, ports=allocate_ports(), seed=seed_parameters(True, now.date().isoformat())))
        return 0

    from report import analyze_run, report

    rounds = options.pairs or (1 if options.mode == 'quick' else 3)
    run_id = options.resume or f'{options.mode}-{now:%Y%m%dT%H%M%SZ}-{secrets.token_hex(4)}'
    root = OUTPUT / run_id
    path = root / 'state.json'
    if options.resume:
        state = json.loads(path.read_text())
        if state['mode'] != options.mode or any(state[key] != value for key, value in inputs.items()):
            raise RuntimeError('Source, versions, settings or mode changed since the last checkpoint.')
        if (options.pairs and state['rounds'] != options.pairs
                or options.mode == 'quick' and state['rounds'] != 1
                or options.mode == 'full' and state['rounds'] < 3):
            raise RuntimeError('Round count differs from the saved plan.')
        ports = state['ports']
        if (state['id'] != run_id or state['plan'] != list(plan(options.mode, state['rounds']))
                or not set(state['completed']).issubset(item['id'] for item in state['plan'])
                or state['seed'] != seed_parameters(options.mode == 'quick', state['seed']['PM_DEMO_SEED_TO'])
                or ports.keys() != PORTS.keys() or len(set(ports.values())) != len(PORTS)
                or any(not isinstance(port, int) or not 1024 <= port <= 65535 for port in ports.values())):
            raise RuntimeError('Invalid benchmark plan.')
        for name, checkpoint in state['completed'].items():
            verify_checkpoint(root, name, checkpoint)
    else:
        root.mkdir()
        state = dict(inputs, id=run_id, mode=options.mode, rounds=rounds, ports=allocate_ports(),
                     seed=seed_parameters(options.mode == 'quick', now.date().isoformat()),
                     plan=list(plan(options.mode, rounds)), completed={}, images={})
        write_json(path, state)
    print('Evidence:', root)
    print(f'Resume: ./run-observability-performance.sh --{options.mode} --resume {run_id}')
    remaining = [spec for spec in state['plan'] if spec['id'] not in state['completed']]
    if remaining:
        with tempfile.TemporaryDirectory(prefix='ngb-obs-') as tmp:
            folder = Path(tmp).resolve()
            prepare_files(folder, files)
            print('Preparing isolated Docker images...')
            state['images'] = provision_images(folder, state['seed'], state['ports'], state['keys'], root, state['images'])
            write_json(path, state)
            for spec in remaining:
                check_inputs(state)
                print(f"[{len(state['completed']) + 1}/{len(state['plan'])}] {spec['id']}")
                directory = root / 'runs' / (spec['id'] + '-' + secrets.token_hex(4))
                directory.mkdir(parents=True)
                with application(folder, state, spec['arm'], directory) as stack:
                    exit_code = run_load(folder, directory, state, spec, stack)
                check_inputs(state)
                print('  Analyzing samples...')
                result = analyze_run(directory, spec, exit_code, options.mode)
                write_json(directory / 'result.json', result)
                hashes = {str(p.relative_to(directory)): file_hash(p)
                          for p in directory.rglob('*') if p.is_file()}
                state['completed'][spec['id']] = {'path': str(directory.relative_to(root)), 'hashes': hashes}
                write_json(path, state)
                report(root, state)
                print('  ', result['errors'] + result['issues'] or 'Measured')
    status = report(root, state)
    print(status, root / 'report.html')
    return 1 if status in ('FAIL', 'INCONCLUSIVE') else 0


def interrupted(signum, frame):
    raise KeyboardInterrupt


def main():
    options = parse(sys.argv[1:])
    os.umask(0o077)
    signal.signal(signal.SIGTERM, interrupted)
    if options.mode == 'check':
        return run(options)
    OUTPUT.mkdir(parents=True, exist_ok=True)
    with (OUTPUT / '.lock').open('a') as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            raise RuntimeError('An observability benchmark is already active.') from None
        return run(options)


if __name__ == '__main__':
    try:
        sys.exit(main())
    except KeyboardInterrupt:
        sys.exit(130)
    except (OSError, ValueError, KeyError, RuntimeError, subprocess.TimeoutExpired) as error:
        print(f'Benchmark stopped. {error}', file=sys.stderr)
        sys.exit(2)
