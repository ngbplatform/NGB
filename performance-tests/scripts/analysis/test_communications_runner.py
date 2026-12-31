"""Exercise the Communications runner's exit trap without starting Docker or k6."""
import os
from pathlib import Path
from shutil import copyfile
import subprocess
from tempfile import TemporaryDirectory
import unittest


class CommunicationsRunnerTests(unittest.TestCase):
    def run_host(self, host_script):
        directory = TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        root = Path(directory.name)
        scripts = root / 'scripts'
        scripts.mkdir()
        runner = scripts / 'run-communications.sh'
        copyfile(Path(__file__).resolve().parents[1] / runner.name, runner)

        def stub(name, body):
            path = scripts / name
            path.write_text('#!/bin/bash\nset -eu\n' + body)
            path.chmod(0o700)

        for tool in ['docker', 'git', 'k6', 'node']:
            stub(tool, 'exit 0')
        stub('mktemp', '''
directory="$PWD/results"
if [[ "$2" == /tmp/ngb-comm-* ]]; then
  directory="$PWD/host-temp"
fi
mkdir "$directory"
echo "$directory"
''')
        stub('dotnet', '''
if [[ "$1" != */CommunicationsHost.dll ]]; then
  exit 0
fi
cd "$TMPDIR"
touch ngb-testcontainers-docker-startup.lock
''' + host_script)
        result = subprocess.run(['bash', str(runner), 'load'], capture_output=True, text=True,
                                env={'PATH': str(scripts) + os.pathsep + os.defpath}, timeout=10)
        return root / 'host-temp', result

    def test_empty_lock_is_removed_and_host_status_is_preserved(self):
        for status in [0, 17]:
            with self.subTest(status=status):
                temp, result = self.run_host(f'exit {status}')
                self.assertEqual(result.returncode, status, result.stderr)
                self.assertFalse(temp.exists())
                self.assertNotIn('Temporary files remain', result.stderr)

    def test_unexpected_files_are_preserved_and_reported(self):
        temp, result = self.run_host('echo diagnostics > report.txt')
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual((temp / 'report.txt').read_text(), 'diagnostics\n')
        self.assertFalse((temp / 'ngb-testcontainers-docker-startup.lock').exists())
        self.assertIn('Temporary files remain', result.stderr)

    def test_nonempty_lock_is_preserved(self):
        temp, result = self.run_host('echo diagnostics > ngb-testcontainers-docker-startup.lock')
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual((temp / 'ngb-testcontainers-docker-startup.lock').read_text(), 'diagnostics\n')
        self.assertIn('Temporary files remain', result.stderr)
