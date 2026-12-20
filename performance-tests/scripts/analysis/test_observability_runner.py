"""Offline contracts for the isolated benchmark. No Docker or databases needed."""
from contextlib import nullcontext, redirect_stderr, redirect_stdout
from io import StringIO
import json
import os
from pathlib import Path
from subprocess import CompletedProcess
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'observability'))
import report
import run
import stack
import workload
from observability import analyze_pairs, counters_valid


def summary(directory, dataset='seed-one', fixture=None):
    directory.mkdir(parents=True, exist_ok=True)
    path = directory / 'summary.json'
    manifest = {'datasetId': dataset, 'settings': {'NGB_PERF_ENABLE_WRITES': 'false'}}
    if fixture:
        manifest['settings']['NGB_PM_FIXTURE_RENT_CHARGE_ID'] = fixture
    stack.write_json(directory / 'summary.manifest.json', manifest)
    stack.write_json(path, {
        'runConfiguration': {'scenarios': {'read': {'executor': 'ramping-vus'}}},
        'metrics': {
            'http_reqs': {'values': {'rate': 100}},
            'http_req_duration': {'values': {'p(95)': 20}},
            'http_req_failed': {'values': {'passes': 0}},
            'ngb_business_operation_failed': {'values': {'passes': 0}},
            'checks': {'values': {'fails': 0}, 'thresholds': {'rate==1': {'ok': True}}},
        },
    })
    return path


def result(spec):
    measurement = dict(count=300, perSecond=10, p95=18, p99=20)
    window = {'from': 10, 'to': 40, 'operations': {'all': measurement}}
    return dict(spec, errors=[], issues=[], windows={'hold': window}, http=dict(httpRps=100, httpP95Ms=20))


class RunnerTests(unittest.TestCase):
    def test_flags_and_plan(self):
        for args in [[], ['--check', '--full'], ['--quick', '--pairs', '3'], ['--full', '--pairs', '2'],
                     ['--check', '--resume', 'x'], ['--quick', '--resume', '../other']]:
            with self.assertRaises(SystemExit), redirect_stderr(StringIO()):
                run.parse(args)
        self.assertEqual(run.parse(['--full', '--pairs', '4']).pairs, 4)
        plan = list(run.plan('full', 3))
        self.assertEqual(len({item['id'] for item in plan}), 90)
        self.assertEqual(''.join(i['arm'] for i in plan), 'ABCDEFFEDCBAABCDEF' * 5)
        self.assertEqual({i['profile'] for i in run.plan('quick', 1)}, {workload.READ})

    def test_check_renders_all_arms_without_starting_a_stack(self):
        with patch.object(run, 'compose_inputs', return_value=('project', {'POSTGRES_IMAGE_TAG': '17'}, {})) as render, \
                patch.object(run, 'compose') as compose, redirect_stdout(StringIO()):
            run.check(dict(seed={}, ports={}, keys=dict(base='a', current='b'), tools={}))
        self.assertEqual([call.args[-1] for call in render.call_args_list], list('ABCDEF'))
        self.assertEqual([call.args[2:] for call in compose.call_args_list], [('config', '--quiet')] * 6)

    def test_isolated_compose(self):
        for arm in 'ABCDEF':
            project = stack.project_id()
            service = dict(build={}, environment={}, ports=['0.0.0.0:443:443'],
                           volumes=[dict(type='volume', source='pm-data', target='/data')])
            config = {'services': {'ngb.pm.api': service}, 'volumes': {'pm-data': {'external': True}}}
            stack.compose_config(config, project, Path('/tmp'), {'api': 30000}, arm, dict(base='old', current='new'))
            self.assertEqual(service['ports'], ['127.0.0.1:30000:443'])
            self.assertEqual(config['volumes'], {'pm-data': {'name': project + '-pm-data'}})
            self.assertIn('old' if arm == 'A' else 'new', service['image'])
            self.assertEqual(service['environment']['Observability__Tracing__SamplingRatio'],
                             {'D': '0.1', 'E': '1', 'F': '1'}.get(arm, '0'))
        with self.assertRaises(ValueError):
            stack.compose_command('ngb.pm')
        service = {'volumes': [dict(type='bind', source='/data', target='/db')]}
        with self.assertRaises(ValueError):
            stack.compose_config({'services': {'ngb.pm.postgres': service}}, project, Path('/tmp'), {}, 'A', {})

    def test_seed_gates_and_schema(self):
        with self.assertRaises(RuntimeError):
            stack.dataset_counts('OK: property management demo data seeded.')
        self.assertEqual(stack.dataset_counts(
            'OK: property management demo data seeded.\n- Buildings created: 2\n'
            '- Lease documents posted: 3\n- Rent Charge documents posted: 7')['Rent Charge documents posted'], 7)
        self.assertEqual(stack.seed_parameters(False, '2026-12-20')['PM_DEMO_SEED_FROM'], '2024-01-01')

    def test_private_runner_mask_does_not_break_non_root_docker_hosts(self):
        with TemporaryDirectory() as directory:
            root = Path(directory)
            source = Path('NGB.PropertyManagement.Api/appsettings.json')
            (root / source.parent).mkdir()
            (root / source).write_text('{}')
            folder = root / 'private'
            folder.mkdir(mode=0o700)

            def simulate_build(*args, **kwargs):
                if args[0] == 'tar':
                    target = folder / 'original' / source
                    target.parent.mkdir()
                    target.write_text('{}')
                if args[0] == 'openssl':
                    (folder / 'key.pem').touch()

            previous_mask = os.umask(0o077)
            try:
                with patch.object(stack, 'ROOT', root), patch.object(stack, 'execute', side_effect=simulate_build):
                    stack.prepare_files(folder, [source])
                for context in ('original', 'candidate'):
                    settings = folder / context / source
                    self.assertEqual(settings.stat().st_mode & 0o777, 0o644)
                    self.assertEqual(settings.parent.stat().st_mode & 0o777, 0o755)
                self.assertEqual(folder.stat().st_mode & 0o777, 0o700)
                self.assertEqual((folder / 'key.pem').stat().st_mode & 0o777, 0o600)
                with patch.object(stack, 'materialize', side_effect=RuntimeError('archive failed')):
                    with self.assertRaisesRegex(RuntimeError, 'archive failed'):
                        stack.prepare_files(folder, [])
                self.assertEqual(os.umask(0o077), 0o077)
            finally:
                os.umask(previous_mask)

    def test_api_startup_failure_is_recorded_without_secrets_or_timeout(self):
        logs = CompletedProcess([], 0, stdout="Unhandled exception. System.UnauthorizedAccessException: "
                                             "Access to the path '/app/appsettings.json' is denied. secret-value")
        with TemporaryDirectory() as directory, patch.object(stack, 'execute', side_effect=[
                RuntimeError('TLS handshake failed'), 'running 0 false']), \
                patch.object(stack.subprocess, 'run', return_value=logs), patch.object(stack.time, 'sleep') as pause:
            with self.assertRaisesRegex(RuntimeError, 'Access denied to /app/appsettings.json'):
                stack.ready('https://127.0.0.1:33333/health', container='test-api', directory=Path(directory))
            pause.assert_not_called()
            evidence = Path(directory, 'startup-error.json').read_text()
            self.assertNotIn('secret-value', evidence)
            self.assertEqual(json.loads(evidence)['lastResponse'], 'TLS handshake failed')

    def test_starting_service_can_become_healthy_after_a_transient_error(self):
        with TemporaryDirectory() as directory, patch.object(stack, 'execute', side_effect=['503', '200']), \
                patch.object(stack, 'startup_failure', return_value=None), patch.object(stack.time, 'sleep') as pause:
            stack.ready('https://127.0.0.1:33333/health', container='test-api', directory=Path(directory))
            pause.assert_called_once()
            self.assertFalse(Path(directory, 'startup-error.json').exists())

    def test_fault_intervals_are_inside_holds(self):
        for profile in workload.PROFILES:
            left, right = (3002, 3598) if profile.endswith('capacity') else (32, 268)
            if profile == 'write-heavy':
                left, right = 60, 1740
            phases = {phase: at + 101 for at, phase in workload.fault_schedule(False, profile)}
            issues = []
            slices = [report.fault_windows(dict(profile=profile, arm=arm), 'full', phases, 100,
                                           {'steady': (left, right)}, issues) for arm in 'BEF']
            self.assertEqual(issues, [])
            self.assertEqual(slices[0], slices[1])
            self.assertEqual(slices[1], slices[2])
            self.assertEqual(list(slices[2]), ['slow', 'offline', 'recovery'])
        report.fault_windows(dict(profile=workload.READ, arm='F'), 'quick', {}, 100, {'hold': (12, 98)}, issues)
        self.assertTrue(issues)

    def test_drops_and_signals(self):
        record = dict(httpErrors=0, businessErrors=0, failedChecks=0, drops=None)
        for executor, valid in [('ramping-vus', True), ('constant-arrival-rate', False), (None, False)]:
            config = {'scenarios': {'load': {'executor': executor}}}
            self.assertEqual(counters_valid(dict(runConfiguration=config, metrics={}), record), valid)
        self.assertFalse(counters_valid(dict(metrics={'dropped_iterations': {}}), dict(record, drops=1)))
        totals = {f'{phase}/{signal}': dict(requests=1, received=5, forwarded=5 * int(phase != 'offline'),
                                           errors=int(phase == 'offline'))
                  for phase in ['healthy', 'slow', 'offline', 'recovery'] for signal in ['metrics', 'traces']}
        self.assertEqual(report.export_issues('F', totals), [])
        self.assertTrue(report.export_issues('C', totals))
        self.assertTrue(report.export_issues('E', {}))
        totals['recovery/traces']['forwarded'] = 0
        self.assertTrue(report.export_issues('F', totals))

    def test_per_seed_ids_are_normalized_only_for_verified_templates(self):
        with TemporaryDirectory() as directory:
            a, b = [summary(Path(directory) / name, fixture=name) for name in ('a', 'b')]
            self.assertEqual(analyze_pairs('A-B', [(a, b)])['comparablePairs'], 0)
            fixtures = {path: dict(id=path.parent.name, fingerprint='same') for path in [a, b]}
            self.assertEqual(analyze_pairs('A-B', [(a, b)], fixtures=fixtures)['comparablePairs'], 1)
            fixtures[a]['fingerprint'] = 'different'
            self.assertEqual(analyze_pairs('A-B', [(a, b)], fixtures=fixtures)['comparablePairs'], 0)
            fixtures[a] = dict(id='other', fingerprint='same')
            self.assertEqual(analyze_pairs('A-B', [(a, b)], fixtures=fixtures)['comparablePairs'], 0)

    def test_budgets_noise_and_insufficient_pairs(self):
        before = result(dict(arm='A'))
        after = result(dict(arm='B'))
        after['windows']['hold']['operations']['all']['p95'] *= 1.04
        _, notes = report.window_changes([(before, after)] * 3, 2)
        self.assertIn('hold p95Growth exceeds 2%', notes)
        _, notes = report.window_changes([(before, after), (before, before), (before, before)], 2)
        self.assertIn('hold p95Growth needs more samples', notes)
        state = dict(mode='full', plan=[{}], rounds=3)
        self.assertEqual(report.verdict(state, [], []), 'INCOMPLETE')
        self.assertEqual(report.verdict(state, [dict(before, profile='read')], []), 'INCONCLUSIVE')
        self.assertEqual(report.verdict(state, [dict(before, errors=['missing metrics'])], []), 'FAIL')

    def test_resume_skips_completed_runs_and_rejects_changes(self):
        with TemporaryDirectory() as directory, redirect_stdout(StringIO()):
            output = Path(directory)
            inputs = dict(keys={}, source='source', settings='settings')
            attempts = []

            def load(folder, dest, state, spec, project):
                attempts.append(spec['arm'])
                if len(attempts) == 3:
                    raise KeyboardInterrupt
                summary(dest / 'k6')
                return 0

            with patch.object(run, 'OUTPUT', output), patch.object(run, 'source_files', return_value=[]), \
                    patch.object(run, 'prerequisites', return_value=inputs), patch.object(run, 'prepare_files'), \
                    patch.object(run, 'allocate_ports', return_value=dict(zip(stack.PORTS, range(5000, 5004)))), \
                    patch.object(run, 'provision_images', return_value={'demo': 'sha'}), \
                    patch.object(run, 'application', return_value=nullcontext()), \
                    patch.object(run, 'run_load', side_effect=load), patch.object(run, 'check_inputs'), \
                    patch.object(report, 'analyze_run', side_effect=lambda _, spec, *args: result(spec)):
                with self.assertRaises(KeyboardInterrupt):
                    run.run(run.parse(['--quick']))
                root = next(output.iterdir())
                self.assertEqual(report.read(root / 'report.json')['status'], 'INCOMPLETE')
                resume = run.parse(['--quick', '--resume', root.name])
                self.assertEqual(run.run(resume), 0)
                self.assertEqual(attempts, list('ABCCDEF'))
                self.assertEqual(report.read(root / 'report.json')['status'], 'QUICK')
                self.assertIn('6 of 6', (root / 'report.html').read_text())
                with patch.dict(inputs, {'source': 'changed'}), self.assertRaises(RuntimeError):
                    run.run(resume)
                next(root.glob('runs/*/result.json')).write_text('{}')
                with self.assertRaisesRegex(RuntimeError, 'evidence changed'):
                    run.run(resume)

    def test_full_report_with_all_profiles(self):
        with TemporaryDirectory() as directory:
            root = Path(directory)
            plan = list(run.plan('full', 3))
            state = dict(id='test', mode='full', plan=plan, rounds=3, completed={})
            for spec in plan:
                dest = root / spec['id']
                summary(dest / 'k6')
                stack.write_json(dest / 'result.json', result(spec))
                state['completed'][spec['id']] = {'path': spec['id']}
            self.assertEqual(report.report(root, state), 'REVIEW')
            comparisons = report.read(root / 'report.json')['comparisons']
            self.assertEqual(len(comparisons), 30)
            self.assertTrue(all(item['comparablePairs'] == 3 for item in comparisons))

    def test_posting_template_uses_private_api_and_stdin_credentials(self):
        env = dict(NGB_TEST_USERNAME='user', NGB_TEST_PASSWORD='test-password',
                   KEYCLOAK_TESTER_CLIENT_ID='tester', KEYCLOAK_TESTER_CLIENT_SECRET='test-secret',
                   KEYCLOAK_TOKEN_URL='http://pm-keycloak.localhost:32100/token',
                   NGB_API_BASE_URL='https://127.0.0.1:32101')
        identifier = 'fedcba98-7654-3210-fedc-ba9876543210'
        fields = dict(lease_id={'id': 'lease'}, period_from_utc='2026-05-01', period_to_utc='2026-05-31',
                      due_on_utc='2026-05-02', amount='100')
        responses = [{'access_token': 'token-value'}, {'items': [{'id': identifier}]}, {'payload': {'fields': fields}}]
        with patch.object(workload, 'execute', side_effect=map(json.dumps, responses)) as request:
            fixture = workload.posting_template(env)
        self.assertEqual(fixture['id'], identifier)
        self.assertIn('pm-keycloak.localhost:32100:127.0.0.1', request.call_args_list[0].args)
        self.assertEqual(request.call_args_list[-1].args[-1],
                         env['NGB_API_BASE_URL'] + '/api/documents/pm.rent_charge/' + identifier)
        for call in request.call_args_list:
            self.assertNotIn('test-password', str(call.args))
            self.assertNotIn('test-secret', str(call.args))
            self.assertNotIn('token-value', str(call.args))
        with patch.object(workload, 'execute', side_effect=['{"access_token":"abc"}', '{"items":[]}']):
            with self.assertRaisesRegex(RuntimeError, 'No synthetic rent charge'):
                workload.posting_template(env)

    def test_writes_cannot_silently_fall_back_to_reads_or_replays(self):
        lifecycle = ('ngb_pm_lifecycle_branch', {'tags': {'branch': 'write'}, 'value': 1}, 10)
        post = ('ngb_pm_posting_succeeded', {'tags': {'postingMode': 'fresh'}, 'value': 1}, 11)
        with patch.object(report, 'points', return_value=[lifecycle]):
            self.assertEqual(report.verify_writes(None, 'document-lifecycle'), [])
            self.assertTrue(report.verify_writes(None, 'write-heavy'))
        with patch.object(report, 'points', return_value=[lifecycle, post]):
            self.assertEqual(report.verify_writes(None, 'platform-mixed-capacity'), [])
            post[1]['tags']['postingMode'] = 'replay'
            self.assertTrue(report.verify_writes(None, 'platform-mixed-capacity'))
            lifecycle[1]['tags']['branch'] = 'missing_fixture'
            self.assertTrue(report.verify_writes(None, 'document-lifecycle'))

    def test_failed_setup_cleans_only_the_private_project(self):
        with TemporaryDirectory() as directory:
            folder = Path(directory)
            (folder / 'cert').mkdir()
            (folder / 'control').mkdir()
            (folder / 'cert/servercert.pfx').touch()
            project = stack.project_id()
            state = dict(seed={}, ports={'grafana': 23501}, images={}, keys={})
            inputs = (project, {'ASPNET_CERT_PASS': 'temporary'}, {'services': {}})
            with patch.object(stack, 'compose_inputs', return_value=inputs), patch.object(stack, 'execute'), \
                    patch.object(stack, 'check_project_name'), patch.object(stack, 'compose') as compose, \
                    patch.object(stack, 'ready', side_effect=RuntimeError('unavailable')):
                with self.assertRaisesRegex(RuntimeError, 'unavailable'):
                    with stack.application(folder, state, 'A', folder):
                        self.fail('Setup failed before load')
            self.assertEqual(compose.call_args.args[0], project)
            self.assertEqual(compose.call_args.args[2:4], ('down', '--volumes'))
            self.assertTrue(report.read(folder / 'cleanup.json')['removed'])
