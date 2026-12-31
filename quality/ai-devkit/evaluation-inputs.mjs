import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { join } from 'node:path'
import { verifyCliArchive } from '../../packaging/templates/content/infrastructure/ngb/archive.mjs'
import { digest } from '../../packaging/templates/content/infrastructure/ngb/kit-contracts.mjs'
import { readBytes } from '../../packaging/templates/content/infrastructure/ngb/kit-files.mjs'
import { sourceHashes } from '../external-consumer/source-files.mjs'
import { agentClients, agentScope } from './agent-scope.mjs'

export async function evaluationInputs(repository, candidate, candidatePath, selected = null) {
  const root = join(repository, 'quality/ai-devkit')
  const matrixBytes = await readFile(join(root, 'agent-evaluations.json'))
  const matrix = JSON.parse(matrixBytes)
  assert.deepEqual([...matrix.clients].sort(), agentClients, 'The agent matrix must cover both clients exactly once.')
  const manifestBytes = await readFile(join(candidatePath, 'release-manifest.json'))
  assert.equal(digest(manifestBytes), candidate.manifestSha256, 'Candidate manifest changed during evaluation.')
  const manifest = JSON.parse(manifestBytes)
  const sources = await sourceHashes(repository, Object.keys(manifest.derivedInputs))
  assert.equal(digest(JSON.stringify(sources)), manifest.sourceTreeSha256, 'Sources differ from the sealed candidate.')
  const cli = verifyCliArchive(candidate.files[candidate.cli], candidate.version)
  const inputs = {
    matrixSha256: digest(matrixBytes),
    version: candidate.version,
    artifacts: manifest.artifacts,
    derivedInputs: manifest.derivedInputs,
    sourceFixtureSha256: manifest.sourceFixtureSha256,
    kitSha256: digest(cli.files.get('package/infrastructure/ngb/kit-payload.json')),
    cliSha256: digest(candidate.files[candidate.cli]),
    templateSha256: digest(candidate.files[candidate.template]),
    artifactsSha256: Object.fromEntries(Object.entries(candidate.files).map(([path, bytes]) => [path, digest(bytes)])),
    packages: Object.fromEntries(Object.entries(candidate.files)
      .filter(([path]) => path.endsWith('.nupkg') && path !== candidate.template || path === candidate.ui)
      .map(([path, bytes]) => [path, digest(bytes)])),
    oracles: {},
    evaluators: {},
    acceptanceRunners: {},
    fixturePreparers: {},
    acceptanceSupport: {},
  }
  for (const task of matrix.tasks) {
    inputs.oracles[task.id] = digest(await readFile(join(root, `evaluation-oracles/${task.id}.mjs`)))
  }
  // Default to shared ownership. Only files hashed explicitly for one evaluator
  // can be left out of the other client's source fingerprint.
  const clientSources = new Set()
  for (const client of matrix.clients) {
    inputs.evaluators[client] = {}
    for (const family of ['discovery', 'development', 'upgrade']) {
      const profilePath = `${client}-${family}-profile.json`
      const runnerPath = `evaluate-${client}-${family}.mjs`
      clientSources.add(`quality/ai-devkit/${profilePath}`)
      clientSources.add(`quality/ai-devkit/${runnerPath}`)
      if (selected && selected !== client) continue
      const profile = await readBytes(root, profilePath)
      const runner = await readBytes(root, runnerPath)
      inputs.evaluators[client][family] = profile && runner ? {
        clientVersion: JSON.parse(profile).clientVersion,
        profileSha256: digest(profile),
        runnerSha256: digest(runner),
        outputRedactorSha256: digest(await readFile(join(root, 'agent-output.mjs'))),
      } : null
    }
  }
  clientSources.add('quality/ai-devkit/upgrade-launcher.mjs')
  if (!selected || selected === 'claude') {
    inputs.evaluators.claude.launcherSha256 = digest(await readFile(join(root, 'upgrade-launcher.mjs')))
  }
  inputs.sharedSourceSha256 = digest(JSON.stringify(sources.filter(([path]) => !clientSources.has(path))))
  for (const family of ['development', 'upgrade']) {
    inputs.acceptanceRunners[family] = digest(await readFile(join(root, `run-${family}-oracle.mjs`)))
    const preparer = family === 'development' ? 'prepare-development-fixture.mjs' : 'prepare-upgrade-evaluation.mjs'
    inputs.fixturePreparers[family] = digest(await readFile(join(root, preparer)))
  }
  for (const path of ['../external-consumer/matrix.json', 'evaluation-data.mjs', 'evaluation-inputs.mjs', 'example-evidence.mjs', 'development-evidence.mjs',
    'verify-agents.mjs', 'run-agent-evaluations.mjs', 'evaluation-state.mjs', 'evaluation-worker.mjs',
    'agent-clients.mjs', 'agent-scope.mjs', 'agent-runs.mjs',
    'review-agent-source.mjs', 'review-contracts.mjs', 'review-source-context.mjs', 'agent-availability.mjs', 'source-review-profile.json']) {
    inputs.acceptanceSupport[path] = digest(await readFile(join(root, path)))
  }
  return agentScope(matrix, inputs, selected)
}
