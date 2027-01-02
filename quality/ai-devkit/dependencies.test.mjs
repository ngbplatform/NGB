import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import test from 'node:test'
import { argumentsFor, planUpgrade } from '../../packaging/templates/content/infrastructure/ngb/contracts.mjs'
import {
  nodeRange, nodeRuntimeCheck, npmRange, npmRuntimeCheck, verifyDependencyPolicy,
} from '../../packaging/templates/content/infrastructure/ngb/dependencies.mjs'
import policy from '../../packaging/templates/content/infrastructure/ngb/dependency-policy.json' with { type: 'json' }

const template = new URL('../../packaging/templates/content/', import.meta.url)
const text = path => readFile(new URL(path, template), 'utf8')
const item = version => ({ version, resolved: 'https://registry.npmjs.org/example' })

function application(packages, manifest = {}) {
  return {
    'Directory.Build.props': '<NgbPlatformVersion>3.6.0</NgbPlatformVersion>',
    'Sample.csproj': '<PackageReference Include="NGB.Platform.Core" Version="3.6.0" />',
    'web/package.json': JSON.stringify({ dependencies: { '@ngbplatform/ui': '3.6.0' }, ...manifest }),
    'web/package-lock.json': JSON.stringify({ lockfileVersion: 3, packages }),
  }
}

test('application tools accept stable Node 26 releases across the whole major', () => {
  assert.equal(nodeRange, '>=26 <27')
  for (const version of ['26.0.0', '26.13.0', '26.13.1', '26.13.2', '26.99.99']) {
    assert.equal(nodeRuntimeCheck(version).state, 'passed', version)
  }
  for (const version of ['24.19.0', '25.99.99', '27.0.0', '28.0.1', '26.0.0-rc.1', '26.14.0-nightly', '26.x', '26.01.1']) {
    const check = nodeRuntimeCheck(version)
    assert.equal(check.id, 'tools.node')
    assert.equal(check.required, true)
    assert.equal(check.state, 'failed', version)
    assert.ok(check.message.includes(version))
    assert.ok(check.message.includes(nodeRange))
  }
})

test('npm must support strict script decisions independently of the Node release', () => {
  assert.equal(npmRange, '>=11.20.0')
  for (const version of ['11.20.0', '11.20.1', '11.21.0', '12.0.0']) {
    assert.equal(npmRuntimeCheck(version).state, 'passed', version)
  }
  for (const version of ['', '10.99.0', '11.12.1', '11.19.99', '11.20.0-rc.1', '12.x', '11.020.0']) {
    const check = npmRuntimeCheck(version)
    assert.equal(check.id, 'tools.npm')
    assert.equal(check.required, true)
    assert.equal(check.state, 'failed', version)
    assert.ok(check.message.includes(npmRange))
  }
})

test('upgrade moves template engines to the supported range and preserves custom constraints', () => {
  for (const node of policy.previousEngines) {
    const plan = planUpgrade(application({}, { engines: { node, npm: '>=11' } }), policy.target)
    assert.deepEqual(JSON.parse(plan.changes['web/package.json']).engines, { node: nodeRange, npm: '>=11' })
    assert.deepEqual(plan.dependencyActions, [{ path: 'web/package.json', name: 'node', from: node, to: nodeRange }])
  }
  for (const node of [nodeRange, '26.13.1', '>=26.5 <27', '>=22 <25']) {
    const plan = planUpgrade(application({}, { engines: { node } }), policy.target)
    assert.equal(JSON.parse(plan.changes['web/package.json']).engines.node, node)
    assert.deepEqual(plan.dependencyActions, [])
  }
})

test('the accumulated application refreshes only affected resolutions and preserves application identity', async () => {
  const base = new URL('../upgrade-certification/fixtures/3.6.0/web/', import.meta.url)
  const files = application({})
  for (const name of ['package.json', 'package-lock.json']) {
    files['web/' + name] = await readFile(new URL(name, base), 'utf8')
  }
  const before = structuredClone(files)
  const plan = planUpgrade(files, policy.target)
  assert.deepEqual(files, before)
  assert.deepEqual(plan.dependencyActions.map(change => change.name).sort(), [
    'allowScripts.esbuild@0.28.2', 'allowScripts.fsevents@2.3.3', 'node', 'npm', 'postcss-selector-parser', 'vite', 'ws',
  ])
  const manifest = JSON.parse(plan.changes['web/package.json'])
  assert.deepEqual(manifest.engines, { node: nodeRange, npm: npmRange })
  assert.deepEqual(manifest.allowScripts, { 'esbuild@0.28.2': true, 'fsevents@2.3.3': false })
  assert.equal(manifest.version, JSON.parse(files['web/package.json']).version)
  const original = JSON.parse(files['web/package-lock.json'])
  const staged = JSON.parse(plan.changes['web/package-lock.json'])
  assert.throws(() => verifyDependencyPolicy(policy.target, original), /Unresolved/)
  verifyDependencyPolicy('3.6.0', original)
  for (const { path, minimum } of plan.dependencyActions.filter(change => change.minimum)) {
    assert.ok(!Object.hasOwn(staged.packages, path))
    delete original.packages[path]
    assert.ok(minimum)
  }
  assert.deepEqual(staged, original)
  assert.ok(!Object.hasOwn(plan.changes, 'infrastructure/Dockerfile'))
  assert.equal(argumentsFor(['upgrade', '--to', policy.target, '--apply', '--plan-sha256', 'abc'])['plan-sha256'], 'abc')
})

test('fresh starters remove only the published override and reconcile known Dockerfiles with line endings intact', async () => {
  for (const extra of [{}, { other: '5.1.0' }]) {
    const files = application({ 'node_modules/glob': item('14.0.9') },
      { overrides: { ...extra, 'js-beautify': policy.previousOverrides } })
    const newline = extra.other ? '\r\n' : '\n'
    for (const rule of policy.dockerfiles) {
      const current = await text(rule.path)
      files[rule.path] = current.replace(rule.after, rule.before).replaceAll('\n', newline)
    }
    const { changes } = planUpgrade(files, policy.target)
    for (const rule of policy.dockerfiles) {
      assert.equal(changes[rule.path], (await text(rule.path)).replaceAll('\n', newline))
    }
    assert.deepEqual(JSON.parse(changes['web/package.json']).overrides, extra.other ? extra : undefined)
  }
})

test('custom sources, pins and Dockerfiles require review and unrelated customizations survive', () => {
  const path = 'node_modules/vite'
  const files = application({ [path]: item('7.3.7') }, { devDependencies: { vite: '7.3.7' } })
  assert.throws(() => planUpgrade(files, policy.target), /Review pinned/)
  const custom = { ...item('7.3.7'), resolved: 'file:my-vite' }
  assert.throws(() => planUpgrade(application({ [path]: custom }), policy.target), /custom source/)
  assert.throws(() => planUpgrade(application({ [path]: item('7.3.8-beta') }), policy.target), /non-standard/)
  const overrides = { 'js-beautify': { editorconfig: '5.0.0' } }
  const app = application({ [path]: item('7.4.0'), 'node_modules/other': item('1.0.0') }, { overrides })
  app['web/Dockerfile'] = 'FROM private/image\n# node:26.13.1'
  assert.throws(() => planUpgrade(app, policy.target), /Customized web/)
  app['web/Dockerfile'] = 'FROM node:26.13.1-alpine\nRUN echo custom'
  const { changes } = planUpgrade(app, policy.target)
  assert.equal(changes['web/Dockerfile'], undefined)
  assert.equal(changes['web/package-lock.json'], undefined)
  assert.deepEqual(JSON.parse(changes['web/package.json']).overrides, overrides)
})

test('enforces every nested version floor without downgrading newer lines or changing earlier transitions', async () => {
  const path = 'node_modules/other/node_modules/ws'
  const packages = { [path]: item('8.22.9'), 'node_modules/ws': item('7.5.16'), 'node_modules/vite': item('8.0.0') }
  const { dependencyActions } = planUpgrade(application(packages, { dependencies: {
    '@ngbplatform/ui': '3.6.0', ws: '7.5.16',
  } }), policy.target)
  assert.deepEqual(dependencyActions, [{ path, name: 'ws', from: '8.22.9', minimum: '8.23.4' }])
  assert.throws(() => verifyDependencyPolicy(policy.target, { packages }), /8.22.9/)
  verifyDependencyPolicy(policy.target, JSON.parse(await text('web/package-lock.json')))
  const previous = JSON.parse(JSON.stringify(application(packages)).replaceAll('3.6.0', '3.5.0'))
  assert.deepEqual(planUpgrade(previous, '3.6.0').dependencyActions, [])
  const missing = application({})
  delete missing['web/package-lock.json']
  assert.deepEqual(planUpgrade(missing, policy.target).dependencyActions, [])
})

test('install hook approval requires the reviewed bytes and registry and preserves explicit decisions', () => {
  const [script] = policy.installScripts
  const path = 'node_modules/' + script.name
  const key = script.name + '@' + script.version
  const planned = (resolved, manifest = {}) => {
    const plan = planUpgrade(application({ [path]: resolved }, manifest), policy.target)
    return JSON.parse(plan.changes['web/package.json']).allowScripts
  }
  assert.deepEqual(planned(script), { [key]: true })
  assert.equal(planned({ ...script, resolved: 'file:local' }), undefined)
  assert.equal(planned({ ...script, integrity: 'sha512-other' }), undefined)
  assert.equal(planned({ ...script, version: '0.28.3' }), undefined)
  assert.deepEqual(planned(script, { allowScripts: { [key]: false } }), { [key]: false })
  for (const allowScripts of [{}, { 'file:local.tgz': true, 'untrusted@1.0.0': false }]) {
    const scripts = { preinstall: 'node check.cjs', postinstall: 'node generate.cjs', prepare: 'node prepare.cjs' }
    const files = application({ [path]: script }, { engines: { node: policy.previousEngines[0] }, allowScripts, scripts })
    const plan = planUpgrade(files, policy.target)
    const manifest = JSON.parse(plan.changes['web/package.json'])
    assert.deepEqual(manifest.scripts, scripts)
    assert.deepEqual(manifest.allowScripts, allowScripts)
  }
})
