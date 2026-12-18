import assert from 'node:assert/strict'
import { portablePath } from '../../packaging/templates/content/infrastructure/ngb/kit-contracts.mjs'
import { browserTestCounts, frontendCoverage, frontendTestCounts } from '../../packaging/templates/content/infrastructure/ngb/evidence.mjs'
import { passingBrowserCases } from './example-evidence.mjs'

export function verifyFixtureBuild(bytes, sources) {
  const report = JSON.parse(bytes)
  assert.equal(report.command, 'validate')
  assert.equal(report.status, 'passed', 'The fixture must pass installed CLI build validation before inference.')
  assert.deepEqual(report.sourceInputs, sources, 'The build report must cover the exact initial application sources.')
  for (const id of ['architecture.declarations', 'build.contracts', 'execution.inputs']) {
    assert.equal(report.checks.find(check => check.id === id)?.state, 'passed', `Missing successful fixture check: ${id}.`)
  }
  assert.ok(report.checks.every(check => check.state === 'passed'), 'Fixture validation has incomplete or failed checks.')
}

export function developmentPrompt(task, application) {
  const context = [
    `The application root is ${application}.`,
    'This offline editing profile overrides the verification commands in installed guidance.',
    'The runner already verified the starting application with validate --profile build and restored the candidate dependencies.',
    'Skip ngb.mjs validate (including --profile build), ngb.mjs test and package installation. These commands can require network access or Docker.',
    'Use the supplied PATH, DOTNET_CLI_HOME, NUGET_PACKAGES and TMPDIR. You may inspect installed public packages in NUGET_PACKAGES.',
    'After all source and test edits, build the complete solution from the application root.',
    'dotnet build EquipmentInspection.slnx -c Release --no-restore -m:1 -nodeReuse:false -p:UseSharedCompilation=false',
    'The sandbox blocks shell network, Docker and local sockets. Leave test execution to the independent runner after source review.',
    'Keep installed guidance and existing build/dependency inputs unchanged.',
    'Work without questions or human assistance.',
  ]
  return `${task.prompt}\n\n${context.join('\n')}`
}

export function requiresFrontendAcceptance(task) {
  return ['existing-document-change', 'permission-correction'].includes(task)
}

export function assertFrontendUnchanged(task, before, after) {
  const paths = new Set([...Object.keys(before), ...Object.keys(after)])
  const changed = [...paths].filter(path => path.startsWith('web/') && before[path] !== after[path]).sort()
  assert.ok(changed.length === 0, `${task} is a backend-only task. Changed frontend files: ${changed.join(', ')}`)
}

export function reviewFrontendTests(changed, reviewed) {
  const tests = changed.filter(path => /^web\/tests\/.+\.ts$/.test(path)).sort()
  assert.deepEqual(reviewed, tests, 'Review every changed frontend test source before executing it.')
}

export function frontendUnitFailure(report) {
  const failures = (report?.testResults ?? []).flatMap(file => {
    const assertions = (file.assertionResults ?? []).filter(result => result.status === 'failed')
    return assertions.map(result => result.fullName || result.title || file.name)
  }).filter(name => typeof name === 'string' && name.length > 0)
  return failures.length
    ? `${failures.length} frontend test(s) failed: ${failures.slice(0, 3).map(name => name.replace(/\s+/g, ' ').slice(0, 240)).join('; ')}`
    : null
}

export function verifyAuthoredFrontend({ files, webRoot, unit, coverage, browser }) {
  const prefix = webRoot.replaceAll('\\', '/').replace(/\/$/, '') + '/'
  const paths = Object.keys(files).filter(path => path.startsWith('web/')).map(path => path.slice(4)).sort()
  const sources = paths.filter(path => path.startsWith('src/')
    && /\.(?:[cm]?[jt]sx?|vue)$/.test(path) && !/\.d\.[cm]?ts$/.test(path))
  const unitCounts = frontendTestCounts(unit)
  const unitFiles = unit.testResults.map(file => {
    assert.equal(typeof file.name, 'string', 'Missing frontend test source identity.')
    const normalized = file.name.replaceAll('\\', '/')
    assert.ok(normalized.startsWith(prefix), 'Frontend tests ran outside the reviewed application.')
    return portablePath(normalized.slice(prefix.length))
  }).sort()
  assert.deepEqual(unitFiles, paths.filter(path => /^tests\/unit\/.+\.spec\.ts$/.test(path)),
    'Frontend unit discovery must include every application test file exactly once.')
  const browserFiles = [...passingBrowserCases(browser, webRoot).keys()].sort()
  assert.deepEqual(browserFiles, paths.filter(path => /^tests\/e2e\/.+\.spec\.ts$/.test(path)),
    'Browser discovery must include every application test file exactly once.')
  return {
    status: 'passed',
    unit: unitCounts,
    browser: browserTestCounts(browser),
    coverage: frontendCoverage(coverage, sources, webRoot),
  }
}
