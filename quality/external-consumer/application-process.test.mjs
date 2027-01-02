import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { createHash } from 'node:crypto'
import { cp, mkdir, mkdtemp, readFile, readdir, rm, symlink, writeFile } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { dirname, join, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'
import test from 'node:test'
import {
  applicationFiles, commitUpgrade, loadCandidate, managedPackageFiles,
} from '../../packaging/templates/content/infrastructure/ngb/application.mjs'
import { toolVersion } from '../../packaging/templates/content/infrastructure/ngb/contracts.mjs'
import { nodeRange, npmRange } from '../../packaging/templates/content/infrastructure/ngb/dependencies.mjs'
import { archive, entry } from '../ai-devkit/fixtures/cli.mjs'

const repository = resolve(dirname(fileURLToPath(import.meta.url)), '../..')
const cli = join(repository, 'ngb.mjs')

async function temporary(t) {
  const path = await mkdtemp(join(tmpdir(), 'ngb-application-process-'))
  t.after(() => rm(path, { recursive: true, force: true }))
  return path
}

test('unsupported Node versions stop create and both upgrade modes before accessing application or package files', async t => {
  const root = await temporary(t)
  const run = (version, args) => {
    const setup = `Object.defineProperty(process.versions, 'node', { value: ${JSON.stringify(version)} })`
    return spawnSync(process.execPath, ['--import', 'data:text/javascript,' + encodeURIComponent(setup), cli, ...args], {
      cwd: root, encoding: 'utf8', env: { ...process.env, PATH: root },
    })
  }
  for (const version of ['25.9.0', '27.0.0']) {
    const create = run(version, ['create', 'NewApp', '--packages', 'missing'])
    assert.equal(create.status, 2, create.stderr)
    assert.ok(create.stdout.includes(version))
    assert.ok(create.stdout.includes(nodeRange))
    for (const flags of [[], ['--apply']]) {
      const result = run(version, ['upgrade', '--app', 'missing', '--to', toolVersion, '--format', 'json', ...flags])
      assert.equal(result.status, 2, result.stderr)
      const report = JSON.parse(result.stdout)
      assert.equal(report.command, 'upgrade')
      assert.equal(report.status, 'failed')
      assert.deepEqual(report.checks.map(check => check.id), ['tools.node'])
      assert.ok(report.checks[0].message.includes(version))
      assert.ok(report.checks[0].message.includes(nodeRange))
    }
    assert.equal(run(version, ['--help']).status, 0)
    const doctor = run(version, ['doctor', '--format', 'json'])
    assert.equal(doctor.status, 2, doctor.stderr)
    const checks = JSON.parse(doctor.stdout).checks
    assert.equal(checks.find(check => check.id === 'tools.node').state, 'failed')
    assert.ok(checks.some(check => check.id === 'tools.npm'))
    assert.equal(run(version, ['recover', '--format', 'json']).status, 0)
  }
  assert.deepEqual(await readdir(root), [])
})

test('an unsupported npm stops preview, apply and build profiles before reading application files', async t => {
  const root = await temporary(t)
  const run = args => spawnSync(process.execPath, [cli, ...args, '--format', 'json'], {
    cwd: root, encoding: 'utf8', env: { ...process.env, PATH: root },
  })
  const upgrade = ['upgrade', '--app', 'missing', '--to', toolVersion]
  const missing = run(upgrade)
  assert.equal(missing.status, 2, missing.stderr)
  assert.equal(JSON.parse(missing.stdout).checks[0].id, 'tools.npm')

  await writeFile(join(root, 'npm'), '#!/bin/sh\necho 11.19.1\n', { mode: 0o700 })
  for (const args of [upgrade, [...upgrade, '--apply'], ['validate', '--profile', 'build'], ['test'],
    ['test', '--profile', 'unit'], ['certify', '--profile', 'external-application']]) {
    const result = run(args)
    assert.equal(result.status, 2, result.stderr)
    const { checks } = JSON.parse(result.stdout)
    assert.deepEqual(checks.map(check => check.id), ['tools.npm'])
    assert.equal(checks[0].state, 'failed')
    assert.ok(checks[0].message.includes('11.19.1'))
    assert.ok(checks[0].message.includes(npmRange))
  }
  const doctor = JSON.parse(run(['doctor']).stdout)
  assert.equal(doctor.checks.find(check => check.id === 'tools.npm').state, 'failed')
  assert.equal(doctor.checks.find(check => check.id === 'tools.node').state, 'passed')
  assert.deepEqual(await readdir(root), ['npm'])
})

test('public command reports usage and refuses invalid requests without creating an application', async t => {
  const root = await temporary(t)
  const help = spawnSync(process.execPath, [cli, '--help'], { cwd: root, encoding: 'utf8' })
  assert.equal(help.status, 0)
  assert.match(help.stdout, /npm exec .*--package=@ngbplatform\/cli@\S+ -- ngb create MyApp --start/)
  assert.doesNotMatch(help.stdout, /--local\b|--packages\b/)
  for (const args of [['invalid'], ['deploy'], ['upgrade', '--to', 'latest'], ['create', '../escape']]) {
    const result = spawnSync(process.execPath, [cli, ...args], { cwd: root, encoding: 'utf8' })
    assert.equal(result.status, 1)
    assert.match(result.stderr, /NGB:/)
  }
  assert.deepEqual(await readdir(root), [])
  await writeFile(join(root, 'owned.txt'), 'keep')
  const existing = spawnSync(process.execPath, [cli, 'create', 'ExistingApp', '--output', root], { cwd: root, encoding: 'utf8' })
  assert.equal(existing.status, 1)
  assert.equal(await readFile(join(root, 'owned.txt'), 'utf8'), 'keep')
})

test('upgrade preview is read-only and failed validation preserves all source and dependency files', async t => {
  const root = await temporary(t)
  const app = join(root, 'app')
  await cp(join(repository, 'quality/upgrade-certification/fixtures/3.1.0'), app, { recursive: true })
  await writeFile(join(app, 'user-customization.txt'), 'uncommitted user work')
  const before = await applicationFiles(app)
  const preview = spawnSync(process.execPath, [cli, 'upgrade', '--app', app, '--to', '3.2.0'], { encoding: 'utf8' })
  assert.equal(preview.status, 0, preview.stderr)
  assert.match(preview.stdout, /Plan only/)
  assert.deepEqual(await applicationFiles(app), before)
  assert.ok(!(await readdir(app)).includes('.ngb'))

  const bin = join(root, 'bin')
  await mkdir(bin)
  await writeFile(join(bin, 'dotnet'), '#!/bin/sh\nexit 19\n', { mode: 0o700 })
  const failed = spawnSync(process.execPath, [cli, 'upgrade', '--app', app, '--to', '3.2.0', '--apply'], {
    env: { ...process.env, PATH: `${bin}:${process.env.PATH}` }, encoding: 'utf8',
  })
  assert.equal(failed.status, 1)
  assert.match(failed.stderr, /dotnet restore/)
  assert.deepEqual(await applicationFiles(app), before)
  assert.ok(!(await readdir(app)).includes('.ngb'))
})

async function upgradeBuild(t, outputs = []) {
  const root = await temporary(t)
  const bin = join(root, 'bin')
  const web = join(root, 'web')
  await mkdir(bin)
  await mkdir(web)
  await mkdir(join(root, 'Api'))
  await writeFile(join(root, 'App.slnx'), '<Solution />')
  await writeFile(join(root, 'Api/packages.lock.json'), JSON.stringify({ dependencies: {} }))
  await writeFile(join(bin, 'dotnet'), '#!/bin/sh\nexit 0\n', { mode: 0o700 })
  const module = new URL('../../packaging/templates/content/infrastructure/ngb/application.mjs', import.meta.url)
  const script = `import { buildApplication } from '${module.href}'
    const result = await buildApplication(process.cwd(), '${toolVersion}', null, true, undefined,
      { quiet: true, outputs: ${JSON.stringify(outputs)} })
    if (result) console.log(JSON.stringify(result))`
  const build = () => spawnSync(process.execPath, ['--input-type=module', '--eval', script], {
    cwd: root, encoding: 'utf8',
    env: { ...process.env, PATH: `${bin}:${process.env.PATH}`, npm_config_ignore_scripts: 'true' },
  })
  return { root, bin, web, build }
}

test('upgrade refreshes locks without hooks and enforces dependency decisions during installation', async t => {
  const { bin, web, build } = await upgradeBuild(t)
  await writeFile(join(web, 'package.json'), JSON.stringify({ engines: { node: nodeRange } }))
  await writeFile(join(web, 'package-lock.json'), JSON.stringify({
    packages: { 'node_modules/@ngbplatform/ui': { version: toolVersion } },
  }))
  await writeFile(join(bin, 'npm'), '#!/bin/sh\necho "$@" >> calls.txt\n', { mode: 0o700 })
  const result = build()
  assert.equal(result.status, 0, result.stderr)
  const calls = (await readFile(join(web, 'calls.txt'), 'utf8')).trim().split('\n')
  assert.match(calls[0], /^install --package-lock-only --ignore-scripts\b/)
  assert.match(calls[0], /--engine-strict\b/)
  assert.match(calls[1], /^ci --strict-allow-scripts --workspaces=false\b/)
  assert.doesNotMatch(calls[1], /--ignore-scripts/)
  assert.equal(calls[2], 'run build')
})

test('real offline npm runs application hooks once, honors local decisions and rejects unreviewed scripts', async t => {
  const { web, build } = await upgradeBuild(t)
  const dependencies = {}
  const allowScripts = { 'file:approved.tgz': true, 'file:blocked.tgz': false }
  const events = ['preinstall', 'install', 'postinstall', 'prepare', 'prebuild', 'build']
  const scripts = Object.fromEntries(events.map(event => [event, 'node lifecycle.cjs']))
  await writeFile(join(web, '.npmrc'), 'offline=true\naudit=false\nfund=false\n')
  await writeFile(join(web, 'lifecycle.cjs'),
    `require('node:fs').appendFileSync('events.txt', process.env.npm_lifecycle_event + '\\n')`)
  for (const name of ['@ngbplatform/ui', 'approved', 'blocked']) {
    const file = name.split('/').at(-1) + '.tgz'
    const manifest = { name, version: toolVersion }
    if (name !== '@ngbplatform/ui') manifest.scripts = { postinstall: 'node install.cjs' }
    await writeFile(join(web, file), archive([
      entry('package/package.json', JSON.stringify(manifest)),
      entry('package/install.cjs', "require('node:fs').writeFileSync('installed', 'yes')"),
    ]))
    dependencies[name] = 'file:' + file
  }
  const manifest = { name: 'offline-app', version: '1.0.0', dependencies, scripts, allowScripts }
  const save = () => writeFile(join(web, 'package.json'), JSON.stringify(manifest))
  await save()
  const result = build()
  assert.equal(result.status, 0, result.stderr)
  const log = () => readFile(join(web, 'events.txt'), 'utf8')
  assert.deepEqual((await log()).trim().split('\n'), events)
  assert.equal(await readFile(join(web, 'node_modules/approved/installed'), 'utf8'), 'yes')
  const blocked = await readdir(join(web, 'node_modules/blocked'))
  assert.ok(blocked.includes('install.cjs'))
  assert.ok(!blocked.includes('installed'))
  assert.deepEqual(JSON.parse(await readFile(join(web, 'package.json'), 'utf8')), manifest)

  delete allowScripts['file:blocked.tgz']
  await save()
  const unreviewed = build()
  assert.equal(unreviewed.status, 1)
  assert.match(unreviewed.stderr, /ESTRICTALLOWSCRIPTS/)
  assert.match(unreviewed.stderr, /blocked@/)
  assert.deepEqual((await log()).trim().split('\n'), events)
})

test('offline upgrade reproduces install and build outputs from clean inputs without trusting stale files', async t => {
  const client = 'web/src/generated/api.ts'
  const theme = 'web/public/generated/theme.css'
  const { web, build } = await upgradeBuild(t, [client, theme])
  await writeFile(join(web, '.npmrc'), 'offline=true\naudit=false\nfund=false\n')
  await writeFile(join(web, 'ui.tgz'), archive([
    entry('package/package.json', JSON.stringify({ name: '@ngbplatform/ui', version: toolVersion })),
  ]))
  const dependencies = { '@ngbplatform/ui': 'file:ui.tgz' }
  const scripts = { postinstall: 'node install.cjs', build: 'node build.cjs' }
  await writeFile(join(web, 'package.json'), JSON.stringify({ name: 'offline-app', version: '1.0.0', dependencies, scripts }))
  await writeFile(join(web, 'schema.txt'), 'export const version = 1')
  await writeFile(join(web, 'build.cjs'), `
const fs = require('node:fs')
fs.mkdirSync('public/generated', { recursive: true })
fs.writeFileSync('public/generated/theme.css', 'body {}')
`)
  const install = `
const fs = require('node:fs')
fs.mkdirSync('src/generated', { recursive: true })
fs.copyFileSync('schema.txt', 'src/generated/api.ts')
`
  await writeFile(join(web, 'install.cjs'), install)
  const passed = build()
  assert.equal(passed.status, 0, passed.stderr)
  const check = JSON.parse(passed.stdout)
  assert.equal(check.state, 'passed')
  assert.deepEqual(check.built, check.replayed)
  assert.deepEqual(Object.keys(check.built).sort(), [theme, client])
  assert.equal(await readFile(join(web, 'src/generated/api.ts'), 'utf8'), 'export const version = 1')

  await writeFile(join(web, 'install.cjs'), '')
  const stale = build()
  assert.equal(stale.status, 1)
  assert.match(stale.stderr, /Missing generated files: web\/src\/generated\/api\.ts/)
  await writeFile(join(web, 'install.cjs'), install + "fs.appendFileSync('src/generated/api.ts', process.cwd())")
  const unstable = build()
  assert.equal(unstable.status, 1)
  assert.match(unstable.stderr, /Non-reproducible generated files: web\/src\/generated\/api\.ts/)

  await writeFile(join(web, 'install.cjs'), install + "fs.writeFileSync('src/generated/other.ts', 'unexpected')")
  const changed = build()
  assert.equal(changed.status, 1)
  assert.match(changed.stderr, /added web\/src\/generated\/other\.ts/)
})

test('upgrade reports divergent generated hashes and never commits an unsuccessful comparison', async t => {
  const { root, bin, web } = await upgradeBuild(t)
  const config = JSON.parse(await readFile(join(repository, 'packaging/templates/content/ngb.config.json'), 'utf8'))
  config.frontend.generatedFiles = ['src/generated/client.ts']
  await writeFile(join(root, 'ngb.config.json'), JSON.stringify(config))
  await writeFile(join(root, 'Directory.Build.props'), '<NgbPlatformVersion>3.1.0</NgbPlatformVersion>')
  await writeFile(join(root, 'Api/Api.csproj'), '<Project><PackageReference Include="NGB.Platform.Core" Version="3.1.0" /></Project>')
  await writeFile(join(web, 'package.json'), JSON.stringify({ dependencies: { '@ngbplatform/ui': '3.1.0' } }))
  await writeFile(join(bin, 'npm'), `#!${process.execPath}
const fs = require('node:fs')
if (process.argv[2] === '--version') console.log('11.20.0')
if (process.argv[2] === 'install') {
  const packages = { 'node_modules/@ngbplatform/ui': { version: '3.2.0' } }
  fs.writeFileSync('package-lock.json', JSON.stringify({ packages }))
}
if (process.argv[2] === 'ci') {
  fs.mkdirSync('src/generated', { recursive: true })
  fs.writeFileSync('src/generated/client.ts', process.cwd())
}
`, { mode: 0o700 })
  const before = await applicationFiles(root)
  const result = spawnSync(process.execPath, [cli, 'upgrade', '--app', root, '--to', '3.2.0', '--apply', '--format', 'json'], {
    cwd: root, encoding: 'utf8', env: { ...process.env, PATH: bin },
  })
  assert.equal(result.status, 2, result.stderr)
  const report = JSON.parse(result.stdout)
  assert.equal(report.command, 'upgrade')
  assert.equal(report.status, 'failed')
  assert.equal(report.applied, false)
  const [check] = report.checks
  const path = 'web/src/generated/client.ts'
  assert.equal(check.id, 'execution.generated')
  assert.deepEqual(check.different, [path])
  assert.notEqual(check.built[path], check.replayed[path])
  assert.deepEqual(await applicationFiles(root), before)
  assert.ok(!(await readdir(root)).includes('.ngb'))
})

test('an install error or a rewritten manifest or lockfile fails the upgrade build', async t => {
  const { web, build } = await upgradeBuild(t)
  await writeFile(join(web, '.npmrc'), 'offline=true\naudit=false\nfund=false\n')
  await writeFile(join(web, 'ui.tgz'), archive([
    entry('package/package.json', JSON.stringify({ name: '@ngbplatform/ui', version: toolVersion })),
  ]))
  const dependencies = { '@ngbplatform/ui': 'file:ui.tgz' }
  const scripts = { postinstall: 'node install.cjs', build: 'node --version' }
  await writeFile(join(web, 'package.json'), JSON.stringify({ name: 'offline-app', version: '1.0.0', dependencies, scripts }))
  await writeFile(join(web, 'install.cjs'), 'process.exit(19)')
  const failed = build()
  assert.equal(failed.status, 1)
  assert.match(failed.stderr, /npm ci failed/)
  for (const file of ['package.json', 'package-lock.json']) {
    await writeFile(join(web, 'install.cjs'), `require('node:fs').appendFileSync('${file}', '\\n')`)
    const result = build()
    assert.equal(result.status, 1)
    assert.ok(result.stderr.includes('scripts changed web/' + file), result.stderr)
  }
})

test('candidate identities reject corruption, path traversal, duplicates and mismatched integrity', async t => {
  const root = await temporary(t)
  await mkdir(join(root, 'nuget-release'))
  await mkdir(join(root, 'npm'))
  const artifacts = []
  for (const path of ['nuget-release/NGB.Platform.Templates.3.2.0.nupkg', 'npm/ngbplatform-ui-3.2.0.tgz']) {
    const bytes = Buffer.from(path)
    await writeFile(join(root, path), bytes)
    const artifact = { path, size: bytes.length, sha256: createHash('sha256').update(bytes).digest('hex') }
    if (path.endsWith('.tgz')) artifact.integrity = `sha512-${createHash('sha512').update(bytes).digest('base64')}`
    artifacts.push(artifact)
  }
  const manifest = { schemaVersion: 1, version: '3.2.0', artifacts }
  const save = value => writeFile(join(root, 'release-manifest.json'), JSON.stringify(value))
  await save(manifest)
  assert.equal((await loadCandidate(root)).version, '3.2.0')
  for (const change of [
    value => { value.artifacts[0].sha256 = '0'.repeat(64) },
    value => { value.artifacts[0].size = 0 },
    value => { value.artifacts[0].path = '../escape' },
    value => { value.artifacts[1].integrity = 'sha512-invalid' },
    value => { value.artifacts.push(value.artifacts[0]) },
    value => { value.artifacts.pop() },
    value => { value.version = 'latest' },
    value => { value.schemaVersion = 2 },
  ]) {
    const invalid = structuredClone(manifest)
    change(invalid)
    await save(invalid)
    await assert.rejects(loadCandidate(root))
  }
})

test('applying dependency changes preserves user code and records recoverable originals', async t => {
  const root = await temporary(t)
  await writeFile(join(root, 'dependency.json'), 'old')
  await writeFile(join(root, 'user.cs'), 'user code')
  const before = await applicationFiles(root)
  await commitUpgrade(root, before, { 'dependency.json': Buffer.from('new'), 'new.lock': Buffer.from('lock') }, {
    source: '3.1.0', target: '3.2.0', guide: 'guide',
  })
  assert.equal(await readFile(join(root, 'dependency.json'), 'utf8'), 'new')
  assert.equal(await readFile(join(root, 'user.cs'), 'utf8'), 'user code')
  const [entry] = await readdir(join(root, '.ngb/transactions'))
  const receipt = JSON.parse(await readFile(join(root, '.ngb/transactions', entry, 'receipt.json'), 'utf8'))
  const original = receipt.files.find(file => file.path === 'dependency.json').before
  assert.equal(await readFile(join(root, '.ngb/transactions', entry, 'objects', original), 'utf8'), 'old')
  assert.equal(receipt.files.find(file => file.path === 'new.lock').before, null)
})

test('user-owned local configuration and edited managed files are never overwritten', async t => {
  const root = await temporary(t)
  assert.deepEqual(await managedPackageFiles(root), {})
  const path = join(root, 'NuGet.Local.Config')
  await writeFile(path, 'user config')
  await assert.rejects(managedPackageFiles(root), /user-owned/)
  await mkdir(join(root, '.ngb'))
  const files = { 'NuGet.Local.Config': createHash('sha256').update('user config').digest('hex') }
  await writeFile(join(root, '.ngb/packages.json'), JSON.stringify({ schemaVersion: 1, files }))
  assert.deepEqual(await managedPackageFiles(root), files)
  await writeFile(path, 'new user edit')
  await assert.rejects(managedPackageFiles(root), /changed or removed/)
  assert.equal(await readFile(path, 'utf8'), 'new user edit')
})

test('concurrent edits and symbolic-link destinations are rejected before writing', async t => {
  const root = await temporary(t)
  await writeFile(join(root, 'dependency.json'), 'old')
  const before = await applicationFiles(root)
  await writeFile(join(root, 'dependency.json'), 'user edit')
  await assert.rejects(commitUpgrade(root, before, { 'dependency.json': Buffer.from('new') }, {}), /changed during validation/)
  await writeFile(join(root, 'added.txt'), 'added')
  await assert.rejects(commitUpgrade(root, before, {}, {}), /files changed/)
  const current = await applicationFiles(root)
  await assert.rejects(commitUpgrade(root, current, { '../escape': Buffer.from('new') }, {}), /Unsafe/)
  await assert.rejects(commitUpgrade(root, current, { '/escape': Buffer.from('new') }, {}), /Unsafe/)
  const outside = await temporary(t)
  await symlink(outside, join(root, '.ngb'))
  await assert.rejects(commitUpgrade(root, current, {}, {}), /symbolic link/)
  await symlink(outside, join(root, 'linked-source'))
  await assert.rejects(applicationFiles(root), /Symbolic link/)
})

test('a failed file replacement restores changes already applied', async t => {
  const root = await temporary(t)
  await writeFile(join(root, 'first.json'), 'first original')
  await writeFile(join(root, 'second.json'), 'second original')
  const before = await applicationFiles(root)
  const failingWrite = async (path, bytes) => {
    if (path.endsWith('second.json')) throw new Error('EIO: injected disk failure')
    await writeFile(path, bytes)
  }
  await assert.rejects(commitUpgrade(root, before, {
    'first.json': Buffer.from('first new'),
    'added.lock': Buffer.from('new lock'),
    'second.json': Buffer.from('second new'),
  }, { source: '3.1.0', target: '3.2.0' }, failingWrite), /EIO/)
  assert.equal(await readFile(join(root, 'first.json'), 'utf8'), 'first original')
  assert.equal(await readFile(join(root, 'second.json'), 'utf8'), 'second original')
  assert.ok(!(await readdir(root)).includes('added.lock'))
})

test('deployment failure keeps writers stopped and never starts target hosts', async t => {
  const root = await temporary(t)
  const bin = join(root, 'bin')
  const calls = join(root, 'calls')
  await mkdir(bin)
  const services = Object.fromEntries(['api', 'jobs', 'web', 'migrator'].map(name => [name, {
    build: { context: '.' }, depends_on: { migrator: { condition: 'service_completed_successfully' } },
  }]))
  const docker = `#!/bin/sh
printf '%s\\n' "$*" >> "$NGB_TEST_CALLS"
case "$*" in
  'compose config --format json') printf '%s\\n' '${JSON.stringify({ services })}' ;;
  'compose run --rm --no-deps migrator') exit 27 ;;
esac
`
  await writeFile(join(bin, 'docker'), docker, { mode: 0o700 })
  const result = spawnSync(process.execPath, [cli, 'deploy', '--app', root, '--backup-confirmed'], {
    env: { ...process.env, PATH: `${bin}:${process.env.PATH}`, NGB_TEST_CALLS: calls }, encoding: 'utf8',
  })
  assert.equal(result.status, 1)
  assert.deepEqual((await readFile(calls, 'utf8')).trim().split('\n'), [
    'compose config --format json', 'compose build', 'compose stop api jobs web', 'compose run --rm --no-deps migrator',
  ])
})

test('deployment restarts a declared monitor alongside the application hosts', async t => {
  const root = await temporary(t)
  const bin = join(root, 'bin')
  const calls = join(root, 'calls')
  await mkdir(bin)
  const services = Object.fromEntries(['api', 'jobs', 'web', 'watchdog', 'migrator'].map(name => [name, {
    build: { context: '.' }, depends_on: { migrator: { condition: 'service_completed_successfully' } },
  }]))
  await writeFile(join(bin, 'docker'), `#!/bin/sh
printf '%s\\n' "$*" >> "$NGB_TEST_CALLS"
case "$*" in
  'compose config --format json') printf '%s\\n' '${JSON.stringify({ services })}' ;;
esac
`, { mode: 0o700 })
  const result = spawnSync(process.execPath, [cli, 'deploy', '--app', root, '--backup-confirmed'], {
    env: { ...process.env, PATH: `${bin}:${process.env.PATH}`, NGB_TEST_CALLS: calls }, encoding: 'utf8',
  })
  assert.equal(result.status, 0, result.stderr)
  assert.deepEqual((await readFile(calls, 'utf8')).trim().split('\n'), [
    'compose config --format json', 'compose build', 'compose stop api jobs web watchdog',
    'compose run --rm --no-deps migrator', 'compose up -d --no-deps api jobs web watchdog',
  ])
})
