import assert from 'node:assert/strict'
import { execFileSync, spawnSync } from 'node:child_process'
import { createHash } from 'node:crypto'
import { mkdir, mkdtemp, readFile, writeFile } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { dirname, join, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'
import { auditedRestore } from '../../quality/external-consumer/audited-restore.mjs'
import { dependencyCache } from '../../quality/external-consumer/dependency-cache.mjs'

const repository = resolve(dirname(fileURLToPath(import.meta.url)), '../..')
const inventory = JSON.parse(await readFile(new URL('./baselines.json', import.meta.url), 'utf8'))
const candidateFeed = resolve(process.argv[2] ?? join(repository, 'artifacts/nuget-release'))
const root = await mkdtemp(join(tmpdir(), 'ngb-api-compatibility-'))
const results = []
const audits = {}
const runtimes = inventory.packages.filter(item => item.kind === 'runtime')
const versions = [...new Set(runtimes.flatMap(item => [item.firstStableInMajor, item.previous]).filter(version => version && version !== inventory.target))]
const xml = value => value.replaceAll('&', '&amp;').replaceAll('"', '&quot;').replaceAll('<', '&lt;')

if (!process.env.NGB_APICOMPAT) {
  execFileSync('dotnet', ['tool', 'restore'], { cwd: repository, stdio: 'inherit' })
}

async function restoreReferences(version, packages, candidate = false) {
  const directory = join(root, version)
  await mkdir(directory)
  await writeFile(join(directory, 'Directory.Build.props'), '<Project />\n')
  await writeFile(join(directory, 'Directory.Build.targets'), '<Project />\n')
  await writeFile(join(directory, 'ReferenceGraph.csproj'), `<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework><EnableDefaultItems>false</EnableDefaultItems></PropertyGroup>
  <ItemGroup><FrameworkReference Include="Microsoft.AspNetCore.App" />
${packages.map(item => `    <PackageReference Include="${item.id}" Version="[${version}]" />`).join('\n')}
  </ItemGroup>
</Project>\n`)
  await writeFile(join(directory, 'NuGet.Config'), `<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources><clear />
    ${candidate ? `<add key="candidate" value="${xml(candidateFeed)}" />` : ''}
    <add key="registry" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <auditSources><clear /><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /></auditSources>
  <packageSourceMapping><clear />
    ${candidate ? '<packageSource key="candidate"><package pattern="NGB.Platform.*" /></packageSource>' : ''}
    <packageSource key="registry"><package pattern="*" /></packageSource>
  </packageSourceMapping>
  <fallbackPackageFolders><clear /></fallbackPackageFolders>
</configuration>\n`)
  const env = { ...process.env, NUGET_PACKAGES: join(directory, 'packages'), NUGET_HTTP_CACHE_PATH: dependencyCache(directory, version).nugetHttp }
  audits[version] = auditedRestore(['ReferenceGraph.csproj', '--configfile', 'NuGet.Config', '--verbosity', 'quiet'],
    directory, env, !candidate)
  const resolved = JSON.parse(execFileSync('dotnet', ['msbuild', 'ReferenceGraph.csproj', '-nologo',
    '-target:ResolveReferences', '-getProperty:TargetFrameworkMoniker', '-getItem:ReferencePath', '-nodeReuse:false'],
  { cwd: directory, env, encoding: 'utf8', maxBuffer: 32 * 1024 * 1024 }))
  const moniker = resolved.Properties.TargetFrameworkMoniker
  const references = resolved.Items.ReferencePath.map(item => item.FullPath)
  assert.ok(typeof moniker === 'string' && moniker.length > 0, 'Missing resolved target framework moniker.')
  assert.ok(references.length > 0 && references.every(path => typeof path === 'string' && path.length > 0),
    'Missing resolved API compatibility references.')
  return { directory, references: `${moniker}|${references.join(',')}` }
}

const candidate = await restoreReferences(inventory.target, runtimes, true)
for (const version of versions) {
  const packages = runtimes.filter(item => item.firstStableInMajor === version || item.previous === version)
  const baseline = await restoreReferences(version, packages)
  for (const item of packages) {
    const id = item.id.toLowerCase()
    const oldArchive = join(baseline.directory, 'packages', id, version, `${id}.${version}.nupkg`)
    const newArchive = join(candidateFeed, `${item.id}.${inventory.target}.nupkg`)
    const args = ['package', newArchive, '--baseline-package', oldArchive,
      '--package-assembly-references', candidate.references,
      '--baseline-package-assembly-references', baseline.references,
      '--exclude-attributes-file', join(repository, 'packaging/nuget/api-compatibility-excluded-attributes.txt'),
      '--enable-rule-cannot-change-parameter-name', '--enable-rule-attributes-must-match']
    const tool = process.env.NGB_APICOMPAT
    const result = spawnSync(tool ?? 'dotnet', tool ? args : ['tool', 'run', 'apicompat', '--', ...args], {
      cwd: repository, encoding: 'utf8', maxBuffer: 32 * 1024 * 1024,
    })
    const output = `${result.stdout ?? ''}${result.stderr ?? ''}`
    if (result.error || result.status !== 0) {
      throw new Error(`API compatibility failed for ${item.id}: ${result.error?.message ?? result.status}\n${output}`)
    }
    if (/Could not resolve|could not be resolved|Could not find a reference|\b(?:CP|PKV)\d{4}\b/i.test(output)) {
      throw new Error(`Unresolved compatibility diagnostic for ${item.id}: ${output}`)
    }
    const sha256 = async filename => createHash('sha256').update(await readFile(filename)).digest('hex')
    results.push({ package: item.id, baseline: version, baselineSha256: await sha256(oldArchive), candidateSha256: await sha256(newArchive), status: 'passed' })
    console.log(`Compatible: ${item.id} ${version} -> ${inventory.target}`)
  }
}
await writeFile(join(candidateFeed, 'api-compatibility.json'), `${JSON.stringify({ schemaVersion: 1, target: inventory.target, results, audits }, null, 2)}\n`)
console.log(`Verified ${results.length} comparisons using isolated public registry baselines.`)
