import assert from 'node:assert/strict'
import { digest, distinctPaths, portablePath } from './kit-contracts.mjs'

const sourceOutput = /^src\/generated\/(?:[\w-]+\/)*[\w-]+(?:\.[\w-]+)*\.(?:[cm]?[jt]s|[jt]sx|vue|s?css)$/
const publicOutput = /^public\/generated\/(?:[\w-]+\/)*[\w-]+(?:\.[\w-]+)*\.(?:css|svg)$/
const protectedPart = /(?:^|[./_-])(?:tests?|specs?|e2e|fixtures?|config|setup|vitest|playwright|coverage|dist|bin|obj|node_modules|TestResults)(?:$|[./_-])/i

export function generatedPaths(frontend, browserConfig) {
  if (!Object.hasOwn(frontend, 'generatedFiles')) return []
  const files = frontend.generatedFiles
  assert.ok(Array.isArray(files), 'frontend.generatedFiles must be a list of exact file paths.')
  const directory = portablePath(frontend.path)
  assert.ok(!/(?:^|\/)\.|^backups?(?:\/|$)/i.test(directory), 'Generated files require an inspected frontend directory.')
  const paths = files.map(file => {
    portablePath(file)
    const path = `${directory}/${file}`
    assert.ok((sourceOutput.test(file) || publicOutput.test(file)) && !protectedPart.test(path)
      && path.toLowerCase() !== browserConfig.toLowerCase(), `Invalid generated file: ${path}`)
    return path
  })
  distinctPaths(paths)
  return paths.sort()
}

export function inputSnapshot(files, outputs) {
  const declared = new Set(outputs)
  const sources = []
  const generated = []
  const entries = Object.entries(files).sort(([left], [right]) => left.localeCompare(right, 'en'))
  for (const [path, bytes] of entries) {
    const group = declared.has(path) ? generated : sources
    group.push([path, digest(bytes)])
  }
  return { sources: Object.fromEntries(sources), generated: Object.fromEntries(generated) }
}

export function inputChanges(before, after) {
  const added = Object.keys(after).filter(path => !Object.hasOwn(before, path)).sort()
  const removed = Object.keys(before).filter(path => !Object.hasOwn(after, path)).sort()
  const modified = Object.keys(before).filter(path => Object.hasOwn(after, path) && before[path] !== after[path]).sort()
  const changes = { added, modified, removed }
  const details = Object.entries(changes).filter(([, paths]) => paths.length)
    .map(([kind, paths]) => `${kind} ${paths.join(', ')}`)
  return { changes, message: details.join('. ') }
}

export function compareGeneration(paths, built, replayed) {
  const absent = paths.filter(path => !Object.hasOwn(built, path) || !Object.hasOwn(replayed, path))
  const different = paths.filter(path => Object.hasOwn(built, path) && Object.hasOwn(replayed, path)
    && built[path] !== replayed[path])
  const problems = []
  if (absent.length) problems.push(`Missing generated files: ${absent.join(', ')}`)
  if (different.length) problems.push(`Non-reproducible generated files: ${different.join(', ')}`)
  return {
    id: 'execution.generated',
    required: true,
    state: problems.length ? 'failed' : 'passed',
    message: problems.length ? problems.join('. ') : `Verified ${paths.length} generated files against a clean frontend build.`,
    built, replayed, absent, different,
  }
}
