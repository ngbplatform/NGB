import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { readFile } from 'node:fs/promises'
import { dirname, join, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'
import { verifyDependencyPolicy } from '../../packaging/templates/content/infrastructure/ngb/dependencies.mjs'
import { atomicJson } from './checkpoints.mjs'
import { npmFindings, nugetFindings } from './dependency-audit.mjs'
import { digest } from './release-contracts.mjs'

const repository = resolve(dirname(fileURLToPath(import.meta.url)), '../..')
const root = resolve(process.argv[2] ?? join(repository, 'artifacts/release-candidate'))
const readJson = async path => JSON.parse(await readFile(path, 'utf8'))
const matrix = await readJson(join(repository, 'quality/external-consumer/matrix.json'))
const artifactManifestSha256 = digest(await readFile(join(root, 'release-manifest.json')))
const npm = {}
const nuget = {}

async function auditWeb(name, directory, report) {
  const manifestSha256 = digest(await readFile(join(directory, 'package.json')))
  const bytes = await readFile(join(directory, 'package-lock.json'))
  const lockSha256 = digest(bytes)
  if (report) {
    assert.equal(manifestSha256, report.webManifestSha256, `Manifest changed for ${name}.`)
    assert.equal(lockSha256, report.webLockSha256, `Lockfile changed for ${name}.`)
  }
  const lock = JSON.parse(bytes)
  assert.ok(lock.lockfileVersion >= 3 && Object.keys(lock.packages).length > 1, `Empty dependency graph: ${name}`)
  verifyDependencyPolicy(matrix.target, lock)
  const result = spawnSync('npm', ['audit', '--package-lock-only', '--include=dev', '--audit-level=high',
    '--ignore-scripts', '--json', '--prefer-online', '--registry=https://registry.npmjs.org',
    ...(lock.packages[''].workspaces ? [] : ['--workspaces=false'])], {
    cwd: directory, encoding: 'utf8', timeout: 120000, maxBuffer: 16 * 1024 * 1024,
  })
  try {
    npm[name] = { manifestSha256, lockSha256, ...npmFindings(result) }
  } catch (error) {
    throw new Error(`Dependency Security failed for ${name}: ${error.message}`, { cause: error })
  }
  console.log(`[Dependency Security] ${name}: ${npm[name].counts.total} npm findings`)
}

const output = join(root, 'certification/dependency-security.json')
let status = 'failed'
try {
  for (const directory of ['ui', 'ui/ngb-crm-web', 'packaging/templates/content/web',
    'ai-devkit/examples/equipment-inspection/web', 'quality', 'docs', 'performance-tests']) {
    await auditWeb(directory, join(repository, directory))
  }

  const compatibility = await readJson(join(root, 'nuget-release/api-compatibility.json'))
  assert.equal(compatibility.target, matrix.target)
  for (const version of new Set([matrix.target, ...compatibility.results.map(item => item.baseline)])) {
    const audit = compatibility.audits[version]
    assert.equal(audit.historical, version !== matrix.target)
    nuget[version] = nugetFindings(audit.diagnostics.join('\n'), audit.historical)
  }
  for (const profile of Object.keys(matrix.profiles)) {
    const report = await readJson(join(root, 'certification', `${profile}.json`))
    assert.equal(report.profile, profile, 'Mismatched dependency profile.')
    assert.equal(report.status, 'passed')
    assert.equal(report.target, matrix.target)
    assert.equal(report.artifactManifestSha256, artifactManifestSha256)
    assert.equal(report.nugetAudit.historical, false)
    nuget[profile] = nugetFindings(report.nugetAudit.diagnostics.join('\n'), false)
    await auditWeb(profile, join(root, 'certification/dependencies', profile), report)
  }
  status = 'passed'
} finally {
  await atomicJson(output, {
    schemaVersion: 1, status, artifactManifestSha256, target: matrix.target,
    checkedAt: new Date().toISOString(), npm, nuget,
  })
}
