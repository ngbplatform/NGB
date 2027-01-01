import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { createHash } from 'node:crypto'
import { mkdir, mkdtemp, readFile, rm, writeFile } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'
import test from 'node:test'

const matrix = JSON.parse(await readFile(new URL('./matrix.json', import.meta.url)))
const script = fileURLToPath(new URL('./dependency-security.mjs', import.meta.url))
const hash = bytes => createHash('sha256').update(bytes).digest('hex')

test('Dependency Security checks actual target locks and separates historical API diagnostics', async t => {
  const root = await mkdtemp(join(tmpdir(), 'ngb-dependency-security-'))
  t.after(() => rm(root, { recursive: true, force: true }))
  const manifest = JSON.stringify({ version: matrix.target })
  const artifactManifestSha256 = hash(manifest)
  await writeFile(join(root, 'release-manifest.json'), manifest)
  await mkdir(join(root, 'nuget-release'))
  const audit = { historical: false, diagnostics: [] }
  const compatibility = { target: matrix.target, results: [{ baseline: matrix.source }], audits: {
    [matrix.target]: audit, [matrix.source]: { historical: true, diagnostics: ['NU1903: old dependency'] },
  } }
  const api = join(root, 'nuget-release/api-compatibility.json')
  await writeFile(api, JSON.stringify(compatibility))
  const bytes = await readFile(new URL('../../packaging/templates/content/web/package-lock.json', import.meta.url))
  const webManifest = JSON.stringify(JSON.parse(bytes).packages[''])
  const directory = name => join(root, 'certification/dependencies', name)
  for (const profile of Object.keys(matrix.profiles)) {
    await mkdir(directory(profile), { recursive: true })
    await writeFile(join(directory(profile), 'package-lock.json'), bytes)
    await writeFile(join(directory(profile), 'package.json'), webManifest)
    await writeFile(join(root, 'certification', profile + '.json'), JSON.stringify({
      profile, target: matrix.target, status: 'passed', artifactManifestSha256, nugetAudit: audit,
      webManifestSha256: hash(webManifest), webLockSha256: hash(bytes),
    }))
  }
  const npm = `#!${process.execPath}
const assert = require('node:assert/strict')
for (const arg of ['audit', '--package-lock-only', '--ignore-scripts', '--include=dev', '--audit-level=high']) {
  assert.ok(process.argv.includes(arg))
}
const high = Number(process.cwd().endsWith('/' + process.env.FAIL_PROFILE))
const counts = { info: 0, low: 0, moderate: 0, high, critical: 0, total: high }
console.log(JSON.stringify({ auditReportVersion: 2, metadata: { vulnerabilities: counts },
  vulnerabilities: high ? { example: { severity: 'high' } } : {} }))
`
  await writeFile(join(root, 'npm'), npm, { mode: 0o700 })
  const run = (fail = 'none') => spawnSync(process.execPath, [script, root], {
    encoding: 'utf8', env: { ...process.env, PATH: root, FAIL_PROFILE: fail },
  })
  const output = join(root, 'certification/dependency-security.json')
  const failed = run('notes-upgrade')
  assert.notEqual(failed.status, 0)
  assert.match(failed.stderr, /notes-upgrade.*Unsafe npm/)
  assert.equal(JSON.parse(await readFile(output)).status, 'failed')
  const result = run()
  assert.equal(result.status, 0, result.stderr)
  const report = JSON.parse(await readFile(output))
  assert.equal(report.status, 'passed')
  assert.equal(report.artifactManifestSha256, artifactManifestSha256)
  assert.deepEqual(report.nuget[matrix.source], compatibility.audits[matrix.source])
  for (const name of Object.keys(matrix.profiles)) assert.equal(report.npm[name].lockSha256, hash(bytes))
  await writeFile(join(directory('core-upgrade'), 'package-lock.json'), bytes + '\n')
  assert.match(run().stderr, /Lockfile changed for core-upgrade/)
  assert.equal(JSON.parse(await readFile(output)).status, 'failed')
  await writeFile(join(directory('core-upgrade'), 'package-lock.json'), bytes)
  await writeFile(join(directory('core-upgrade'), 'package.json'), webManifest + '\n')
  assert.match(run().stderr, /Manifest changed for core-upgrade/)
  await writeFile(join(directory('core-upgrade'), 'package.json'), webManifest)
  const otherProfile = await readFile(join(root, 'certification/notes-upgrade.json'))
  await writeFile(join(root, 'certification/core-upgrade.json'), otherProfile)
  assert.match(run().stderr, /Mismatched dependency profile/)
  audit.diagnostics.push('NU1903: current dependency')
  await writeFile(api, JSON.stringify(compatibility))
  assert.match(run().stderr, /NuGet dependency audit failed/)
})
