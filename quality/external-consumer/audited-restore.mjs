import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { nugetFindings } from './dependency-audit.mjs'

export function auditedRestore(args, cwd, env, historical) {
  const result = spawnSync('dotnet', ['restore', ...args, '-p:NuGetAudit=true',
    '-p:NuGetAuditMode=all', '-p:NuGetAuditLevel=low'], {
    cwd, env, encoding: 'utf8', maxBuffer: 32 * 1024 * 1024, timeout: 900000,
  })
  if (result.error) throw result.error
  const output = result.stdout + result.stderr
  const scope = historical ? 'historical' : 'target'
  if (output.trim()) console.log(`[NuGet ${scope}] ${output.trim()}`)
  assert.equal(result.status, 0, `NuGet ${scope} restore failed.`)
  return nugetFindings(output, historical)
}
