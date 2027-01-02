import assert from 'node:assert/strict'
import { readdir, readFile } from 'node:fs/promises'
import test from 'node:test'
import { nodeRange, nodeRuntimeCheck, npmRange } from '../../packaging/templates/content/infrastructure/ngb/dependencies.mjs'
import { toolchain } from './environment.mjs'

test('host tools, CI and Linux quality image use one version contract', async () => {
  const dockerfile = await readFile(new URL('./Dockerfile.quality', import.meta.url), 'utf8')
  const workflow = await readFile(new URL('../../.github/workflows/platform-packages.yml', import.meta.url), 'utf8')
  assert.ok(dockerfile.includes(`dotnet/sdk:${toolchain.dotnet}`))
  assert.ok(dockerfile.includes(`node:${toolchain.node}`))
  assert.ok(dockerfile.includes(`grafana/k6:${toolchain.k6}@sha256:`))
  assert.ok(dockerfile.includes(`playwright:v${toolchain.playwright}-noble`))
  assert.ok(workflow.includes(`dotnet-version: ${toolchain.dotnet}`))
  assert.ok(workflow.includes(`node-version: ${toolchain.node}`))
  for (const file of ['../../quality/package-lock.json', '../../ui/package-lock.json']) {
    const lock = JSON.parse(await readFile(new URL(file, import.meta.url), 'utf8'))
    assert.equal(lock.packages['node_modules/@playwright/test'].version, toolchain.playwright)
    const browsers = Object.entries(lock.packages)
      .filter(([path]) => /(?:^|\/)node_modules\/playwright(?:-core)?$/.test(path))
    assert.ok(browsers.length > 0, `Missing browser runtime in ${file}`)
    for (const [path, dependency] of browsers) {
      assert.equal(dependency.version, toolchain.playwright, `${file}: ${path} differs from the browser image.`)
    }
  }
})

test('application engines follow the CLI range while automation and images keep exact Node pins', async () => {
  const source = path => readFile(new URL('../../' + path, import.meta.url), 'utf8')
  const template = 'packaging/templates/content'
  const policy = JSON.parse(await source(template + '/infrastructure/ngb/dependency-policy.json'))
  assert.equal(nodeRuntimeCheck(toolchain.node).state, 'passed')
  assert.equal(policy.dockerfiles.find(rule => rule.path === 'web/Dockerfile').required, `node:${toolchain.node}`)
  assert.equal(policy.target, JSON.parse(await source('quality/external-consumer/matrix.json')).target)
  const applications = ['ui', 'ui/ngb-crm-web', template + '/web', 'ai-devkit/examples/equipment-inspection/web']
  for (const path of [...applications, 'quality', 'docs', 'performance-tests']) {
    const manifest = JSON.parse(await source(path + '/package.json'))
    const lock = JSON.parse(await source(path + '/package-lock.json'))
    assert.equal(manifest.engines.node, applications.includes(path) ? nodeRange : toolchain.node, path)
    if (applications.includes(path)) assert.equal(manifest.engines.npm, npmRange, path)
    assert.deepEqual(lock.packages[''].engines, manifest.engines, path)
    if (path === 'ui') assert.deepEqual(lock.packages['ngb-crm-web'].engines, manifest.engines)
    assert.equal(manifest.overrides?.['js-beautify'], undefined, path)
    const esbuild = lock.packages['node_modules/esbuild']
    if (esbuild) {
      const events = lock.packages['node_modules/fsevents']
      assert.deepEqual(manifest.allowScripts, {
        [`esbuild@${esbuild.version}`]: true,
        [`fsevents@${events.version}`]: false,
      }, path)
    }
  }
  for (const workflow of ['container-images', 'docs', 'platform-packages', 'publish-platform-release']) {
    const yaml = await source(`.github/workflows/${workflow}.yml`)
    const pins = [...yaml.matchAll(/node-version:\s*(\S+)/g)]
    assert.ok(pins.length > 0)
    for (const [, version] of pins) assert.equal(version, toolchain.node, workflow)
  }
  const build = await source(template + '/web/Dockerfile')
  assert.match(build, /COPY \. \.[\s\S]*npm ci --strict-allow-scripts --workspaces=false --engine-strict/)
  assert.doesNotMatch(build, /npm ci[^\n]*--ignore-scripts/)
  const ui = JSON.parse(await source('ui/package.json'))
  for (const path of [template + '/web', ...ui.workspaces.filter(item => item.endsWith('-web')).map(item => 'ui/' + item)]) {
    const dockerfile = await source(path + '/Dockerfile')
    assert.equal(dockerfile.match(/^FROM node:([\d.]+)/m)?.[1], toolchain.node, path)
  }
  assert.ok((await source('performance-tests/scripts/observability/stack.py')).includes(`'node:${toolchain.node}'`))
})

test('generated and application database hosts install GSSAPI in the runtime before dropping privileges', async () => {
  const repository = new URL('../../', import.meta.url)
  const paths = (await readdir(repository)).filter(path => /^NGB\..+\.(Api|BackgroundJobs|Migrator)$/.test(path))
  assert.ok(paths.length > 0)
  for (const path of ['packaging/templates/content/infrastructure', ...paths]) {
    const dockerfile = await readFile(new URL(path + '/Dockerfile', repository), 'utf8')
    const runtime = dockerfile.split(/^FROM /m).find(stage => /^mcr\.microsoft\.com\/dotnet\/(?:aspnet|runtime):/.test(stage))
    assert.match(runtime, /apt-get install -y --no-install-recommends libgssapi-krb5-2[\s\S]*USER \$APP_UID/, path)
  }
})
