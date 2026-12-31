import assert from 'node:assert/strict'
import { digest } from '../../packaging/templates/content/infrastructure/ngb/kit-contracts.mjs'

export const agentClients = ['claude', 'codex']

export function agentArguments(args) {
  const positional = []
  let client = null
  for (let index = 0; index < args.length; index++) {
    const arg = args[index]
    if (arg === '--client') {
      assert.equal(client, null, 'Specify --client only once.')
      client = args[++index]
      assert.ok(agentClients.includes(client), 'Expected --client claude or --client codex.')
    } else {
      assert.ok(arg && !arg.startsWith('-'), `Unexpected AI Kit argument: ${arg}`)
      positional.push(arg)
    }
  }
  return { client, positional, options: client ? ['--client', client] : [] }
}

export function agentScope(matrix, inputs, client) {
  if (!client) return { matrix, inputs }
  assert.ok(matrix.clients.includes(client), 'Unknown agent client.')
  return {
    matrix: { ...matrix, clients: [client] },
    inputs: { ...inputs, evaluators: { [client]: inputs.evaluators[client] } },
  }
}

// Workers and their independent oracles use the same package snapshot even
// when the other client's runner changes between inference and acceptance.
// The final report is always bound to the original, fully verified release.
export function evaluationManifest(matrix, inputs, client) {
  const scope = agentScope(matrix, inputs, client)
  return `${JSON.stringify({
    schemaVersion: 1,
    version: inputs.version,
    artifacts: inputs.artifacts,
    evaluation: { client, inputsSha256: digest(JSON.stringify(scope.inputs)) },
  }, null, 2)}\n`
}
