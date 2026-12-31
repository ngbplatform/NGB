import assert from 'node:assert/strict'
import { mkdir, readFile, writeFile } from 'node:fs/promises'
import { dirname, join } from 'node:path'
import { readOptionalJson } from '../external-consumer/checkpoints.mjs'
import { digest } from '../../packaging/templates/content/infrastructure/ngb/kit-contracts.mjs'
import { readBytes } from '../../packaging/templates/content/infrastructure/ngb/kit-files.mjs'
import { discoverAgentClients, verifyAgentAccess } from './agent-clients.mjs'
import { evaluationManifest } from './agent-scope.mjs'
import { evaluationFamily } from './evaluation-data.mjs'
import { evaluationState } from './evaluation-state.mjs'

export async function agentRuns(repository, matrix, inputs) {
  const profiles = {}
  for (const client of matrix.clients) {
    profiles[client] = {}
    for (const family of ['discovery', 'development', 'upgrade']) {
      profiles[client][family] = JSON.parse(await readFile(new URL(`./${client}-${family}-profile.json`, import.meta.url)))
    }
  }
  const review = JSON.parse(await readFile(new URL('./source-review-profile.json', import.meta.url)))
  const discover = (scope, settings) => discoverAgentClients(repository, scope, settings, process.env, { authenticate: false })
  const clients = await discover(matrix, profiles)
  // A Codex-only run still needs the independent reviewer. Its version comes
  // from the review contract, independently of Claude's evaluation profiles.
  let reviewer = clients[review.client]
  if (reviewer?.version !== review.clientVersion) {
    const separate = await discover({ ...matrix, clients: [review.client] }, { [review.client]: { review } })
    reviewer = separate[review.client]
  }

  const binary = ({ version, sha256 }) => ({ version, sha256 })
  return matrix.clients.map(client => {
    const manifest = evaluationManifest(matrix, inputs, client)
    const evaluator = clients[client]
    const identity = { client, manifestSha256: digest(manifest), evaluator: binary(evaluator), reviewer: binary(reviewer) }
    const key = digest(JSON.stringify(identity))
    const root = join(repository, 'artifacts/ai-devkit/evaluation-runs', client, key)
    return { client, identity, root, manifest, evaluator, reviewer, reviewClient: review.client }
  })
}

export async function checkAgentRuns(runs, matrix, scenario) {
  const access = new Map()
  for (const { client, root, identity, evaluator, reviewer, reviewClient } of runs) {
    const previous = await readOptionalJson(join(root, 'state.json'))
    const check = previous && await evaluationState(root, identity, { log: () => {} })
    let completed = 0
    let total = 0
    for (const context of matrix.workingDirectories) {
      for (const task of matrix.tasks) {
        const name = `${client}/${context}/${task.id}`
        if (scenario && name !== scenario) continue
        total++
        const phases = evaluationFamily(task.id) === 'discovery' ? ['inference'] : ['inference', 'review', 'acceptance']
        let passed = true
        for (const phase of phases) {
          const step = `${name}/${phase}`
          const last = previous?.steps[step]?.at(-1)
          if (last?.status === 'failed') {
            throw new Error(`Agent step ${step} previously failed. Inspect ${join(root, last.directory)}. No automatic model retry is permitted.`)
          }
          if (last?.status === 'passed') {
            assert.ok(passed, `Missing prerequisite checkpoint for ${step}.`)
            await check(step, () => assert.fail('Preflight must not execute an evaluation.'))
          } else {
            passed = false
            if (phase === 'inference') access.set(evaluator.executable, client)
            if (phase === 'review') access.set(reviewer.executable, reviewClient)
          }
        }
        if (passed) completed++
      }
    }
    console.log(`Agent ${client}: ${completed}/${total} current scenarios. Checkpoints: ${root}`)
  }
  for (const [executable, client] of access) await verifyAgentAccess(client, executable)
}

export async function prepareAgentSnapshot(run, candidate) {
  const directory = join(run.root, 'candidate')
  const save = async (path, bytes) => {
    const existing = await readBytes(directory, path, 128 * 1024 * 1024)
    if (existing) {
      assert.equal(digest(existing), digest(bytes), `Agent package snapshot changed: ${path}`)
      return
    }
    await mkdir(dirname(join(directory, path)), { recursive: true })
    await writeFile(join(directory, path), bytes, { flag: 'wx', mode: 0o400 })
  }
  await mkdir(directory, { recursive: true })
  for (const [path, bytes] of Object.entries(candidate.files)) await save(path, bytes)
  await save('release-manifest.json', run.manifest)
  return directory
}
