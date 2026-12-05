import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { cp, mkdir, mkdtemp, readFile, writeFile } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { dirname, join, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'
import { acquireCli } from '../../packaging/templates/content/infrastructure/ngb/acquisition.mjs'
import { hashDirectory, verifyFrozenFixture } from '../external-consumer/contracts.mjs'

const directory = dirname(fileURLToPath(import.meta.url))
const repository = resolve(directory, '../..')
const prior = JSON.parse(await readFile(join(directory, 'source-3.3.0.json'), 'utf8'))
const source = join(directory, 'fixtures/3.3.0')
await verifyFrozenFixture(source, prior)

const work = await mkdtemp(join(tmpdir(), 'ngb-source-3.4-'))
const application = join(work, 'application')
await cp(source, application, { recursive: true })
const published = await acquireCli('3.4.0', { applicationRoot: application })
assert.equal(published.source.kind, 'registry')
const env = { ...process.env, NUGET_PACKAGES: join(work, 'packages'), npm_config_cache: join(work, 'npm-cache') }
const options = { cwd: application, env, stdio: 'inherit' }
execFileSync(process.execPath, [published.entry, 'upgrade', '--app', application, '--to', '3.4.0', '--apply'], options)
const manifest = JSON.parse(await readFile(join(application, 'ai/kit.json'), 'utf8'))
assert.equal(manifest.version, '3.4.0')
execFileSync('dotnet', ['restore', 'CertificationApp.slnx', '--locked-mode', '--configfile', 'NuGet.Config'], options)
execFileSync('dotnet', ['build', 'CertificationApp.slnx', '--no-restore', '-c', 'Release', '-m:1'], options)
const web = { ...options, cwd: join(application, 'web') }
execFileSync('npm', ['ci', '--ignore-scripts'], web)
execFileSync('npm', ['run', 'build'], web)

const destination = join(directory, 'fixtures/3.4.0')
await mkdir(destination)
const generated = new Set(['bin', 'obj', 'dist', 'node_modules', '.ngb', 'TestResults'])
await cp(application, destination, {
  recursive: true,
  filter: path => !path.slice(application.length).split('/').some(part => generated.has(part)),
})
const files = await hashDirectory(destination)
const commit = execFileSync('git', ['rev-list', '-n', '1', 'v3.4.0'], { cwd: repository, encoding: 'utf8' }).trim()
await writeFile(join(directory, 'source-3.4.0.json'), JSON.stringify({
  schemaVersion: 1, fixture: '3.4.0', platformVersion: '3.4.0', authoredFromCommit: commit,
  frozenAtUtc: new Date().toISOString(),
  provenance: 'Frozen 3.3.0 application upgraded by the published 3.4.0 CLI, restored against registry packages and built with its installed Kit.',
  cliBaseline: published.source, files, scope: prior.scope,
}, null, 2) + '\n', { flag: 'wx' })
console.log(`Verified and froze ${Object.keys(files).length} application files.`)
