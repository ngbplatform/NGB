import assert from 'node:assert/strict'
import { execFileSync, spawnSync } from 'node:child_process'
import { createHash } from 'node:crypto'
import { cp, mkdir, mkdtemp, readFile, readdir, realpath, rm, writeFile } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { dirname, join, resolve } from 'node:path'
import test from 'node:test'
import { loadCandidate } from '../../packaging/templates/content/infrastructure/ngb/application.mjs'
import { digest } from '../../packaging/templates/content/infrastructure/ngb/kit-contracts.mjs'
import { sourceHashes } from '../external-consumer/source-files.mjs'
import { agentArguments, evaluationManifest } from './agent-scope.mjs'
import { prepareAgentSnapshot } from './agent-runs.mjs'
import { evaluationInputs } from './evaluation-inputs.mjs'
import { archive, cliFiles, entry } from './fixtures/cli.mjs'

const repository = resolve(import.meta.dirname, '../..')

async function fixture(t) {
  const root = await realpath(await mkdtemp(join(tmpdir(), 'ngb-agent-scope-')))
  t.after(() => rm(root, { recursive: true, force: true }))
  const write = async (path, bytes) => {
    const target = join(root, path)
    await mkdir(dirname(target), { recursive: true })
    await writeFile(target, bytes)
  }
  execFileSync('git', ['init', '--quiet', '--template='], { cwd: root })
  await write('.gitignore', 'artifacts/\n')
  for (const name of await readdir(import.meta.dirname)) {
    if (name.endsWith('.test.mjs') || !/\.(mjs|json)$/.test(name)) continue
    await write(`quality/ai-devkit/${name}`, await readFile(join(import.meta.dirname, name)))
  }
  for (const path of ['ai-devkit/prepare.mjs', 'ai-devkit/guidance.mjs', 'ai-devkit/capabilities.mjs',
    'ui/ngb-ui-framework/src/ngb/primitives/iconNames.ts', 'quality/external-consumer/matrix.json', 'quality/external-consumer/source-files.mjs',
    'quality/ai-devkit/evaluation-oracles/skill-discovery.mjs', 'packaging/templates/content/infrastructure/configuration.mjs',
    'packaging/templates/content/infrastructure/ngb']) {
    await cp(join(repository, path), join(root, path), { recursive: true })
  }
  const matrix = JSON.parse(await readFile(new URL('./agent-evaluations.json', import.meta.url)))
  const version = '3.4.0'
  matrix.version = version
  matrix.tasks = matrix.tasks.filter(task => task.id === 'skill-discovery')
  matrix.workingDirectories = ['root']
  await write('quality/ai-devkit/agent-evaluations.json', JSON.stringify(matrix))
  const packages = {
    [`nuget-release/NGB.Platform.Templates.${version}.nupkg`]: Buffer.from('template'),
    [`nuget-release/NGB.Platform.Runtime.${version}.nupkg`]: Buffer.from('sdk'),
    [`npm/ngbplatform-ui-${version}.tgz`]: Buffer.from('ui'),
    [`npm/ngbplatform-cli-${version}.tgz`]: archive(Object.entries(cliFiles()).map(([name, value]) => entry(name, value))),
  }
  const path = join(root, 'artifacts/sealed')
  const seal = async (sourceCommit = 'first') => {
    const artifacts = []
    for (const [name, bytes] of Object.entries(packages)) {
      await write(`artifacts/sealed/${name}`, bytes)
      artifacts.push({ path: name, size: bytes.length, sha256: digest(bytes),
        integrity: 'sha512-' + createHash('sha512').update(bytes).digest('base64') })
    }
    await write('artifacts/sealed/release-manifest.json', JSON.stringify({
      schemaVersion: 1, version, sourceCommit, sourceTreeSha256: digest(JSON.stringify(await sourceHashes(root, []))),
      derivedInputs: {}, sourceFixtureSha256: digest('source fixture'), artifacts,
    }))
    return await loadCandidate(path)
  }
  const inputsFor = async (candidate, client) => evaluationInputs(root, candidate, path, client)
  return { root, write, seal, inputsFor, packages }
}

test('one client selector may precede or follow the candidate directory', () => {
  assert.deepEqual(agentArguments([]), { positional: [], client: null, options: [] })
  for (const client of ['claude', 'codex']) {
    const options = ['--client', client]
    const expected = { positional: ['candidate'], client, options }
    assert.deepEqual(agentArguments(['candidate', ...options]), expected)
    assert.deepEqual(agentArguments([...options, 'candidate']), expected)
    assert.throws(() => agentArguments([...options, ...options]), /only once/)
  }
  assert.throws(() => agentArguments(['--client']), /Expected/)
  assert.throws(() => agentArguments(['--unknown']), /Unexpected/)
})

test('client sources invalidate their owner and shared changes invalidate both clients', async t => {
  const { root, write, seal, inputsFor, packages } = await fixture(t)
  const candidate = await seal()
  const { matrix, inputs } = await inputsFor(candidate)
  const hashes = async current => {
    const all = await inputsFor(current)
    const result = {}
    for (const client of matrix.clients) {
      const single = await inputsFor(current, client)
      const manifest = evaluationManifest(single.matrix, single.inputs, client)
      assert.equal(manifest, evaluationManifest(all.matrix, all.inputs, client))
      result[client] = digest(manifest)
    }
    return result
  }
  const original = await hashes(candidate)
  const manifest = evaluationManifest(matrix, inputs, 'codex')
  const run = { root: join(root, 'artifacts/codex'), manifest }
  const snapshot = await loadCandidate(await prepareAgentSnapshot(run, candidate))
  assert.equal(snapshot.manifestSha256, original.codex)
  assert.deepEqual(snapshot.files, candidate.files)
  assert.deepEqual(await hashes(await seal('commit-only')), original)
  for (const [name, affected] of [
    ['claude-development-profile.json', ['claude']], ['evaluate-codex-upgrade.mjs', ['codex']],
    ['upgrade-launcher.mjs', ['claude']], ['source-review-profile.json', matrix.clients],
    ['review-agent-source.mjs', matrix.clients], ['evaluation-oracles/skill-discovery.mjs', matrix.clients],
  ]) {
    const path = `quality/ai-devkit/${name}`
    const bytes = await readFile(join(root, path))
    await write(path, Buffer.concat([bytes, Buffer.from('\n')]))
    await assert.rejects(inputsFor(await loadCandidate(join(root, 'artifacts/sealed'))), /Sources differ/)
    const changed = await hashes(await seal('after-fix'))
    for (const client of matrix.clients) assert.equal(changed[client] !== original[client], affected.includes(client), name)
    await write(path, bytes)
  }
  packages['nuget-release/NGB.Platform.Runtime.3.4.0.nupkg'] = Buffer.from('rebuilt')
  const revised = await hashes(await seal())
  for (const client of matrix.clients) assert.notEqual(revised[client], original[client])
})

test('the evidence verifier rejects partial inventories and mismatched worker inputs for a full certificate', async t => {
  const { root, write, seal, inputsFor } = await fixture(t)
  const candidate = await seal()
  const { matrix, inputs } = await inputsFor(candidate)
  const attempts = []
  const task = matrix.tasks[0]
  for (const client of matrix.clients) {
    const evaluator = inputs.evaluators[client].discovery
    const save = async (name, data) => {
      const path = `attempts/${client}/root/${task.id}/${name}`
      const bytes = Buffer.isBuffer(data) ? data : JSON.stringify(data)
      await write(`artifacts/saved/${path}`, bytes)
      return { path, sha256: digest(bytes) }
    }
    const source = async name => save(name, await readFile(join(root, 'quality/ai-devkit', name)))
    const configuration = { profileSha256: evaluator.profileSha256 }
    const producedTreeSha256 = digest('unchanged')
    const acceptance = task.acceptance.map(id => ({ id, state: 'passed' }))
    const oracleSha256 = inputs.oracles[task.id]
    attempts.push({
      client, task: task.id, workingDirectory: 'root', state: 'passed', attempt: 1, elapsedSeconds: 1,
      model: 'fixture', provider: 'fixture', humanAssistance: 'none', platform: matrix.platform, architecture: matrix.architecture,
      ...evaluator, producedTreeSha256, oracleSha256, acceptance, configurationSha256: digest(JSON.stringify(configuration)),
      configuration: await save('configuration.json', configuration), transcript: await save('transcript.jsonl', {}),
      diff: await save('diff.json', {}), profileSource: await source(`${client}-discovery-profile.json`),
      runnerSource: await source(`evaluate-${client}-discovery.mjs`), redactorSource: await source('agent-output.mjs'),
      acceptanceReport: await save('acceptance.json', { status: 'passed', checks: acceptance, producedTreeSha256,
        oracleSha256, runnerSha256: evaluator.runnerSha256 }),
      fixtureManifest: await save('fixture.json', { inputs: { ...evaluator, oracleSha256,
        artifactManifestSha256: digest(evaluationManifest(matrix, inputs, client)), artifactsSha256: inputs.artifactsSha256,
        matrixSha256: inputs.matrixSha256, kitSha256: inputs.kitSha256 } }),
    })
  }
  const verify = async (name, inventory, ...options) => {
    await write('artifacts/saved/evaluations.json', JSON.stringify({ schemaVersion: 1, profile: matrix.profile,
      status: 'passed', ...inventory }))
    return spawnSync(process.execPath, ['quality/ai-devkit/verify-agents.mjs', 'artifacts/sealed',
      `artifacts/${name}`, 'artifacts/saved', ...options], { cwd: root, encoding: 'utf8' })
  }
  const single = await inputsFor(candidate, 'claude')
  const partial = { inputs: single.inputs, attempts: attempts.filter(attempt => attempt.client === 'claude') }
  const clientResult = await verify('client', partial, '--client', 'claude')
  assert.equal(clientResult.status, 0, clientResult.stdout + clientResult.stderr)
  assert.equal((await verify('partial', partial)).status, 2)
  const complete = await verify('complete', { inputs, attempts })
  assert.equal(complete.status, 0, complete.stdout + complete.stderr)
  const report = JSON.parse(await readFile(join(root, 'artifacts/complete/agents.json')))
  assert.equal(report.artifactManifestSha256, candidate.manifestSha256)
  const reference = attempts[0].fixtureManifest
  const path = `artifacts/saved/${reference.path}`
  const data = JSON.parse(await readFile(join(root, path)))
  data.inputs.artifactManifestSha256 = candidate.manifestSha256
  reference.sha256 = digest(JSON.stringify(data))
  await write(path, JSON.stringify(data))
  const invalid = await verify('wrong-client', { inputs, attempts })
  assert.equal(invalid.status, 2)
  assert.match(invalid.stdout, /different client inputs/)
})
