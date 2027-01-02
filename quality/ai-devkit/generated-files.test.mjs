import assert from 'node:assert/strict'
import test from 'node:test'
import { digest } from '../../packaging/templates/content/infrastructure/ngb/kit-contracts.mjs'
import { frontendCoverage } from '../../packaging/templates/content/infrastructure/ngb/evidence.mjs'
import {
  compareGeneration, generatedPaths, inputChanges, inputSnapshot,
} from '../../packaging/templates/content/infrastructure/ngb/generated-files.mjs'

const frontend = 'client'
const configure = files => generatedPaths({ path: frontend, generatedFiles: files }, 'client/playwright.config.ts')
const client = 'src/generated/api/client.ts'
const icon = 'public/generated/theme.svg'

test('only explicitly declared outputs under the configured frontend are eligible', () => {
  assert.deepEqual(generatedPaths({ path: frontend }), [])
  assert.deepEqual(configure([]), [])
  assert.deepEqual(configure([client, icon]), ['client/' + icon, 'client/' + client])
  assert.throws(() => configure(client), /list/)
  assert.throws(() => configure([client, client]), /collision/)
  assert.throws(() => configure([client, client.replace('client', 'Client')]), /collision/)
  for (const path of ['.ngb', 'a/.local', 'backup', 'node_modules/app', 'app/tests', 'app/obj']) {
    assert.throws(() => generatedPaths({ path, generatedFiles: [client] }, 'runner.ts'))
  }
  for (const file of [
    '', '../secret.ts', 'src/generated/../main.ts', 'src/generated', 'src/generated/', 'src/generated/*',
    'src/generated/[a-z].ts', 'src/generated/client?.ts', 'src\\generated\\main.ts', '/src/generated/file.ts',
    'src/bootstrap.ts', 'src/feature/generated/component.vue', 'tests/test.ts', 'src/generated/tests/model.ts',
    'src/generated/api.spec.ts', 'src/generated/api.test.js', 'src/generated/__tests__/client.ts',
    'src/generated/vite.config.ts', 'src/generated/setup.ts', 'src/generated/obj/types.ts', 'src/generated/.env',
    'package.json', 'package-lock.json', 'src/generated/package-lock.json', 'public/generated/manifest.json',
    'ngb.config.json', 'public/runtime-config.js', 'public/generated/main.js', 'src/generated/.hidden.ts',
  ]) {
    assert.throws(() => configure([file]), undefined, file)
  }
  assert.throws(() => generatedPaths({ path: frontend, generatedFiles: [client] }, 'CLIENT/' + client))
})

test('source fingerprints retain generators, config, tests, dependency locks and undeclared siblings', () => {
  const path = frontend + '/' + client
  const files = {
    'client/src/generated/api/owned.ts': 'handwritten',
    'client/package-lock.json': 'locked',
    'client/scripts/generate.mjs': 'generator',
    'client/tests/client.spec.ts': 'test',
    'ngb.config.json': 'config',
    [path]: 'generated',
  }
  const outputs = configure([client])
  const { sources, generated } = inputSnapshot(files, outputs)
  assert.equal(Object.keys(sources).length, 5)
  assert.deepEqual(generated, { [path]: digest('generated') })
  assert.equal(inputSnapshot(files, []).sources[path], generated[path])
  const regenerated = inputSnapshot({ ...files, [path]: 'new' }, outputs)
  assert.deepEqual(regenerated.sources, sources)
  assert.equal(inputChanges(sources, regenerated.sources).message, '')
  assert.deepEqual(inputChanges(generated, regenerated.generated).changes.modified, [path])

  const changed = { ...sources, 'new.ts': 'new', 'client/package-lock.json': 'edited' }
  delete changed['client/tests/client.spec.ts']
  const diff = inputChanges(sources, changed)
  assert.deepEqual(diff.changes, {
    added: ['new.ts'], modified: ['client/package-lock.json'], removed: ['client/tests/client.spec.ts'],
  })
  assert.match(diff.message, /added new\.ts.*modified client\/package-lock\.json.*removed client\/tests\/client\.spec\.ts/)
})

test('both builds must supply every output with identical bytes, even for previously generated files', () => {
  const paths = configure([client, icon])
  const [a, b] = paths
  const built = { [a]: digest('a'), [b]: digest('b') }
  const matched = compareGeneration(paths, built, { ...built })
  assert.equal(matched.state, 'passed')
  assert.equal(matched.required, true)
  assert.deepEqual(matched.built, matched.replayed)
  assert.deepEqual(compareGeneration(paths, {}, built).absent, paths)
  const mismatch = compareGeneration(paths, built, { [b]: digest('different') })
  assert.equal(mismatch.state, 'failed')
  assert.deepEqual(mismatch.absent, [a])
  assert.deepEqual(mismatch.different, [b])
  assert.ok(mismatch.message.includes(a) && mismatch.message.includes(b))
})

test('a generated TypeScript client still requires full per-file frontend coverage', () => {
  const metrics = Object.fromEntries(['lines', 'branches', 'functions', 'statements']
    .map(name => [name, { total: 1, covered: 1, skipped: 0, pct: 100 }]))
  const report = { ['/client/' + client]: metrics }
  assert.equal(frontendCoverage(report, [client], '/client').files, 1)
  assert.throws(() => frontendCoverage({}, [client], '/client'), /every application source/)
  metrics.branches.covered = 0
  assert.throws(() => frontendCoverage(report, [client], '/client'), /branches/)
})
