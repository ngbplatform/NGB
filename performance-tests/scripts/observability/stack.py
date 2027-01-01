"""Disposable PM projects for the observability benchmark. No existing stack is targeted."""
from contextlib import contextmanager
from datetime import date, timedelta
import hashlib
import json
import os
from pathlib import Path
import re
import secrets
import shutil
import socket
import subprocess
import time

HERE = Path(__file__).resolve().parent
PERF = HERE.parents[1]
ROOT = PERF.parent
BASE = 'v3.5.0'
APP = ('api', 'backgroundjobs', 'watchdog')
OWN = (*APP, 'migrator')
INFRA = ('postgres', 'minio', 'keycloak', 'web')
PREFIX = 'ngb.pm.'
PORTS = {'api': 443, 'keycloak': 8080, 'postgres': 5432, 'grafana': 3000}
ENV = {k: os.environ[k] for k in ('HOME', 'PATH', 'TMPDIR', 'DOCKER_CONFIG', 'DOCKER_CONTEXT', 'DOCKER_HOST',
                                  'LANG', 'LC_ALL', 'USER') if k in os.environ}
ENV.update(COMPOSE_DISABLE_ENV_FILE='1', COMPOSE_PARALLEL_LIMIT='2')
MODES = {
    'A': (False, False, 0), 'B': (False, False, 0), 'C': (True, False, 0),
    'D': (True, True, 0.1), 'E': (True, True, 1), 'F': (True, True, 1),
}


def execute(*args, cwd=ROOT, env=ENV, data=None, timeout=120, log=None):
    result = subprocess.run(args, cwd=cwd, text=True, input=data, env=env, timeout=timeout,
                            stdout=log or subprocess.PIPE, stderr=log or subprocess.PIPE)
    if result.returncode:
        # Do not print Compose's rendered environment or credentials in command errors.
        detail = f' (see {log.name})' if log else ''
        raise RuntimeError(f'{" ".join(args[:2])} failed with exit code {result.returncode}{detail}')
    return (result.stdout or '').strip()


def digest(value):
    return hashlib.sha256(json.dumps(value, sort_keys=True).encode()).hexdigest()


def write_json(path, content):
    tmp = path.with_suffix('.tmp')
    tmp.write_text(json.dumps(content, indent=2, allow_nan=False) + '\n')
    tmp.replace(path)


def source_files():
    names = execute('git', 'ls-files', '-z', '--cached', '--others', '--exclude-standard').split('\0')
    for name in sorted(set(names) - {''}):
        path = Path(name)
        top = path.parts[0]
        if (top.startswith('NGB.') and 'Tests' not in top or top == 'docker'
                or name in ('Directory.Build.props', 'Directory.Build.targets', '.dockerignore',
                            'docker-compose.pm.yml', 'global.json', 'run-observability-performance.sh')
                or name.startswith(('performance-tests/', 'ui/ngb-auth-theme/', 'ui/ngb-property-management-web/',
                                    'ui/ngb-ui-framework/', 'ui/package', 'ui/postcss.', 'ui/tailwind.'))):
            if path.name.startswith('.env') or path.suffix in ('.pfx', '.pem', '.key'):
                continue
            file = ROOT / path
            if file.is_file() and not file.is_symlink():
                yield path


def revision(files):
    sha = hashlib.sha256()
    for path in files:
        sha.update(str(path).encode() + b'\0' + hashlib.sha256((ROOT / path).read_bytes()).digest())
    return sha.hexdigest()


def materialize(folder, files):
    # Include uncommitted application changes. Neither build context contains local feeds or PM data.
    candidate = folder / 'candidate'
    original = folder / 'original'
    original.mkdir()
    archive = folder / 'baseline.tar'
    execute('git', 'archive', '--output', str(archive), BASE, '--', 'NGB.*', 'Directory.Build.props',
            'Directory.Build.targets', '.dockerignore')
    execute('tar', '-xf', str(archive), '-C', str(original))
    for path in files:
        if path.parts[0] == 'performance-tests':
            continue
        target = candidate / path
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(ROOT / path, target)
    for context in (candidate, original):
        (context / 'artifacts/nuget').mkdir(parents=True, exist_ok=True)


def seed_parameters(quick, end):
    until = date.fromisoformat(end)
    start = (until.replace(day=1) - timedelta(days=62)).replace(day=1) if quick else date(2024, 1, 1)
    return dict(PM_DEMO_SEED_ENABLED='true', PM_DEMO_DATASET='demo', PM_DEMO_SEED='20260412',
                PM_DEMO_SEED_FROM=start.isoformat(), PM_DEMO_SEED_TO=end,
                PM_DEMO_BUILDINGS='2' if quick else '6', PM_DEMO_UNITS_MIN='5' if quick else '14',
                PM_DEMO_UNITS_MAX='7' if quick else '20', PM_DEMO_TENANTS='30' if quick else '150',
                PM_DEMO_VENDORS='8' if quick else '28', PM_DEMO_OCCUPANCY_RATE='0.74')


def configuration(seed, ports, project):
    # Only take infrastructure versions and non-sensitive settings from the repository.
    referenced = set(re.findall(r'\$\{([A-Z0-9_]+)', (ROOT / 'docker-compose.pm.yml').read_text()))
    values = {}
    for line in (ROOT / '.env.pm').read_text().splitlines():
        key, _, value = line.partition('=')
        if key not in referenced or key in ENV or key.startswith(('DOCKER_', 'COMPOSE_')):
            continue
        if key.endswith(('_PASSWORD', '_SECRET', '_SECRET_KEY', '_API_KEY', '_ACCESS_KEY', '_PASS')):
            value = 'Perf9x' + secrets.token_hex(14)
        values[key] = value
    values.update(seed)
    values.update(COMPOSE_PROJECT_NAME=project, BUILD_CONFIGURATION='Release',
                  PM_DB_NAME='ngb_pm', PM_DB_USER='ngb_pm_app', POSTGRES_ADMIN_USER='ngb_platform_admin',
                  KEYCLOAK_DB_NAME='ngb_pm_keycloak', KEYCLOAK_DB_USER='ngb_pm_keycloak_app',
                  PM_API_PUBLIC_URL=f"https://127.0.0.1:{ports['api']}",
                  KEYCLOAK_HTTP_HOST_PORT=str(ports['keycloak']), KEYCLOAK_PUBLIC_HOST='pm-keycloak.localhost',
                  KEYCLOAK_PUBLIC_URL=f"http://pm-keycloak.localhost:{ports['keycloak']}",
                  KEYCLOAK_INTERNAL_URL='http://ngb.pm.keycloak:8080', KEYCLOAK_SSL_REQUIRED='none',
                  KEYCLOAK_DEMO_ADMIN_USERNAME='benchmark@example.test', KEYCLOAK_DEMO_ADMIN_EMAIL='benchmark@example.test',
                  KEYCLOAK_DEMO_ADMIN_FIRST_NAME='Synthetic', KEYCLOAK_DEMO_ADMIN_LAST_NAME='Benchmark',
                  POSTGRES_HOST_PORT=str(ports['postgres']), PM_API_HTTPS_PORT=str(ports['api']),
                  GRAFANA_HTTP_HOST_PORT=str(ports['grafana']), SEQ_URL='http://ngb.pm.seq',
                  ASPNET_CERT_PATH='/https/servercert.pfx', FEATURE_AI_ASSISTANT='false',
                  MINIO_INTERNAL_ENDPOINT='http://ngb.pm.minio:9000', MINIO_PUBLIC_ENDPOINT='http://ngb.pm.minio:9000',
                  OBSERVABILITY_ENABLED='false', OBSERVABILITY_LOGS_ENABLED='false',
                  OBSERVABILITY_OTLP_ENDPOINT='http://receiver:4318', OBSERVABILITY_OTLP_PROTOCOL='HttpProtobuf')
    return values


def compose_command(project):
    if not re.fullmatch(r'ngbobs[a-f0-9]{12}', project):
        raise ValueError('Expected an isolated benchmark namespace.')
    return ['docker', 'compose', '--env-file', os.devnull, '-p', project]


def render(project, settings):
    config = execute(*compose_command(project), '-f', 'docker-compose.pm.yml', 'config', '--format', 'json',
                     env={**ENV, **settings})
    return json.loads(config)


def image_name(key, service):
    return f'ngb-obs-{key[:16]}/{service}:bench'


def compose_config(config, project, folder, ports, mode, keys):
    compose_command(project)
    config.pop('name', None)
    config['networks'] = {'ngb_pm_network': {'name': project + '-net'}}
    config['volumes'] = {}
    services = config['services']
    services.pop(PREFIX + 'pgadmin', None)
    enabled, tracing, ratio = MODES[mode]
    for name, service in services.items():
        short = name.removeprefix(PREFIX)
        if not name.startswith(PREFIX) or short not in (*OWN, *INFRA, 'grafana', 'seq',
                                                      'minio.init', 'postgres.bootstrap', 'keycloak.init'):
            raise ValueError(f'Unexpected PM service {name}')
        service['container_name'] = project + '-' + short
        service['restart'] = 'no'
        service.pop('ports', None)
        if short in ports:
            service['ports'] = [f'127.0.0.1:{ports[short]}:{PORTS[short]}']
        if 'build' in service:
            build = service['build']
            context = folder / ('original' if mode == 'A' and short in OWN else 'candidate')
            build['context'] = str(context / 'ui' if short == 'web' else context)
            key = keys['base'] if mode == 'A' and short in OWN else keys['current']
            service['image'] = image_name(key, short.removesuffix('.init'))
        for volume in service.get('volumes', []):
            if volume['type'] == 'volume':
                source = volume['source']
                config['volumes'][source] = {'name': project + '-' + source}
            elif volume['type'] == 'bind' and volume.get('read_only'):
                if volume['target'].rstrip('/') == '/https':
                    volume['source'] = str(folder / 'cert')
                else:
                    path = Path(volume['source']).resolve().relative_to(ROOT / 'docker')
                    volume['source'] = str(folder / 'candidate/docker' / path)
            else:
                raise ValueError('Only private volumes and read-only project mounts are allowed.')
        if short in APP:
            env = service['environment']
            env.update(Observability__Enabled=str(enabled).lower(), Observability__Metrics__Enabled='true',
                       Observability__Tracing__Enabled=str(tracing).lower(),
                       Observability__Tracing__SamplingRatio=str(ratio),
                       DOTNET_STARTUP_HOOKS='/benchmark/Probe.dll')
            service['volumes'].append(f'{folder}/probe/out:/benchmark:ro')
    services['receiver'] = {
        'container_name': project + '-receiver', 'image': 'node:26.13.1', 'networks': ['ngb_pm_network'],
        'command': ['node', '/bench/receiver.mjs'], 'read_only': True,
        'volumes': [f'{HERE}/receiver.mjs:/bench/receiver.mjs:ro', f'{folder}/control:/control'],
    }
    return config


def compose(project, config, *args, log=None, timeout=300):
    # JSON is a Compose input too. Escape dollar signs on this second parse.
    return execute(*compose_command(project), '-f', '-', *args,
                   data=json.dumps(config).replace('$', '$$'), timeout=timeout, log=log)


def allocate_ports():
    sockets = []
    try:
        for _ in PORTS:
            listener = socket.socket()
            sockets.append(listener)
            listener.bind(('127.0.0.1', 0))
        return {name: sock.getsockname()[1] for name, sock in zip(PORTS, sockets)}
    finally:
        for sock in sockets:
            sock.close()


def project_id():
    return 'ngbobs' + secrets.token_hex(6)


def compose_inputs(folder, seed, ports, keys, mode):
    project = project_id()
    settings = configuration(seed, ports, project)
    config = compose_config(render(project, settings), project, folder, ports, mode, keys)
    return project, settings, config


def prepare_files(folder, files):
    # Docker copies source files as root. The published hosts run as app and
    # must be able to read appsettings.json from both build contexts.
    # The enclosing temporary directory remains private (0700).
    previous_mask = os.umask(0o022)
    try:
        materialize(folder, files)
    finally:
        os.umask(previous_mask)

    (folder / 'control').mkdir()
    (folder / 'cert').mkdir()
    probe = folder / 'probe'
    probe.mkdir()
    for name in ('Probe.csproj', 'StartupHook.cs'):
        shutil.copyfile(HERE / 'probe' / name, probe / name)
    execute('dotnet', 'build', 'Probe.csproj', '-c', 'Release', '-o', 'out', '-warnaserror', cwd=probe)
    execute('openssl', 'req', '-x509', '-nodes', '-newkey', 'rsa:2048', '-days', '30', '-subj', '/CN=localhost',
            '-keyout', 'key.pem', '-out', 'cert.pem', cwd=folder)


def provision_images(folder, seed, ports, keys, output, saved):
    images = {}
    for mode in ('B', 'A'):
        project, _, config = compose_inputs(folder, seed, ports, keys, mode)
        names = OWN + INFRA if mode == 'B' else OWN
        if not saved:
            with (output / 'build.log').open('a') as log:
                compose(project, config, 'build', *(PREFIX + name for name in names), log=log, timeout=3600)
        for name, service in config['services'].items():
            image = service['image']
            if image in images:
                continue
            if not saved and 'build' not in service and not execute('docker', 'image', 'ls', '-q', image):
                execute('docker', 'pull', image, timeout=900)
            images[image] = execute('docker', 'image', 'inspect', '-f', '{{.Id}}', image)
    if saved and images != saved:
        raise RuntimeError('The Docker images have changed. Start a new series.')
    return images


def dataset_counts(text):
    counts = {k: int(v) for k, v in re.findall(r'^- ([^:\n]+): (\d+)\s*$', text, re.M)}
    if 'OK: property management demo data seeded.' not in text or any(
            counts.get(key, 0) < 1 for key in ('Buildings created', 'Lease documents posted', 'Rent Charge documents posted')):
        raise RuntimeError('Synthetic PM seed is incomplete. No benchmark traffic sent.')
    return counts


def stage(control, phase):
    temp = control / 'phase.tmp'
    temp.write_text(phase)
    temp.replace(control / 'phase')


def check_project_name(project):
    compose_command(project)
    for args in [('ps', '-a'), ('volume', 'ls'), ('network', 'ls')]:
        if execute('docker', *args, '--filter', 'name=' + project, '-q'):
            raise RuntimeError('Benchmark namespace already in use.')


def check_ownership(project, name, container_id):
    actual = execute('docker', 'inspect', '--format',
                     '{{.Id}} {{index .Config.Labels "com.docker.compose.project"}} {{.State.Running}}',
                     project + '-' + name)
    if actual != f'{container_id} {project} true':
        raise RuntimeError(f'Container identity changed for {name}.')


def startup_failure(container):
    status = execute('docker', 'inspect', '--format',
                     '{{.State.Status}} {{.State.ExitCode}} {{.State.OOMKilled}}', container, timeout=10)
    state, code, oom = status.split()
    # Startup errors may appear on stderr before Docker reports the exit.
    # Allowlist diagnostic facts instead of retaining raw application logs.
    logs = subprocess.run(['docker', 'logs', '--tail', '80', container], env=ENV, timeout=10,
                          stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, errors='replace')
    if oom == 'true':
        return 'Container killed due to memory pressure'
    if 'UnauthorizedAccessException' in logs.stdout:
        path = re.search(r"Access to the path '(/app/appsettings(?:\.\w+)?\.json|/benchmark/Probe\.dll|/https/servercert\.pfx)'",
                         logs.stdout)
        if path:
            return 'Access denied to ' + path[1]
    exception = re.search(r'Unhandled exception\. ([\w.]+Exception)\b', logs.stdout)
    if exception:
        return 'Unhandled ' + exception[1]
    if state in ('exited', 'dead'):
        return f'Container {state} with exit code {code}'
    return None


def ready(url, limit=180, *, container, directory):
    deadline = time.monotonic() + limit
    while True:
        try:
            code = execute('curl', '--disable', '--noproxy', '*', '-ksS', '--max-time', '4',
                           '-o', os.devnull, '-w', '%{http_code}', url, timeout=8)
            if code.startswith('2'):
                return
            response = 'HTTP ' + code
        except (RuntimeError, subprocess.TimeoutExpired) as error:
            response = str(error)
        failure = startup_failure(container)
        if failure or time.monotonic() >= deadline:
            reason = failure or 'Readiness timeout'
            write_json(directory / 'startup-error.json',
                       dict(container=container, url=url, reason=reason, lastResponse=response))
            raise RuntimeError(f'{container}: {reason}. No healthy response from {url} ({response}).')
        time.sleep(2)


@contextmanager
def application(folder, state, mode, directory):
    ports = state['ports']
    project, settings, config = compose_inputs(folder, state['seed'], ports, state['keys'], mode)
    check_project_name(project)
    for service in config['services'].values():
        # Pin even non-built infrastructure to the inspected local images.
        service.pop('build', None)
        service['image'] = state['images'][service['image']]
    cert = folder / 'cert/servercert.pfx'
    execute('openssl', 'pkcs12', '-export', '-out', str(cert), '-inkey', 'key.pem', '-in', 'cert.pem',
            '-passout', 'stdin', data=settings['ASPNET_CERT_PASS'] + '\n', cwd=folder)
    cert.chmod(0o644)
    control = folder / 'control'
    stage(control, 'idle')
    (control / 'stats.json').unlink(missing_ok=True)
    write_json(directory / 'project.json', {'project': project, 'mode': mode, 'ports': ports})
    with (directory / 'compose.log').open('a') as log:
        def start(*services):
            compose(project, config, 'up', '-d', '--pull', 'never', '--no-build', *services, log=log, timeout=3600)

        def wait_for(service, url):
            ready(url, container=project + '-' + service, directory=directory)

        try:
            start('receiver', PREFIX + 'grafana')
            wait_for('grafana', f"http://127.0.0.1:{ports['grafana']}/api/health")
            idle = container_stats(project, ['grafana', 'receiver'])
            start()
            counts = dataset_counts(execute('docker', 'logs', project + '-migrator'))
            wait_for('keycloak', f"http://127.0.0.1:{ports['keycloak']}/realms/"
                                 f"{settings['KEYCLOAK_REALM']}/.well-known/openid-configuration")
            wait_for('api', f"https://127.0.0.1:{ports['api']}/health")
            containers = {}
            for name in (*APP, 'postgres', 'keycloak', 'receiver', 'grafana'):
                cid = execute('docker', 'inspect', '-f', '{{.Id}}', project + '-' + name)
                check_ownership(project, name, cid)
                containers[name] = cid
            write_json(directory / 'dataset.json', {'generator': state['seed'], 'counts': counts, 'idle': idle,
                                                    'method': 'Fresh PM seed in new empty volumes'})
            yield project, settings, counts, containers
            for name, cid in containers.items():
                check_ownership(project, name, cid)
        finally:
            compose(project, config, 'down', '--volumes', '--timeout', '12', log=log, timeout=180)
            write_json(directory / 'cleanup.json', {'project': project, 'removed': True})


def container_stats(project, names):
    raw = execute('docker', 'stats', '--no-stream', '--format', '{{json .}}',
                  *(project + '-' + name for name in names), timeout=20)
    return [json.loads(line) for line in raw.splitlines()]
