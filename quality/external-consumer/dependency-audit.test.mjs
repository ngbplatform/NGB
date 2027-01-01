import assert from 'node:assert/strict'
import test from 'node:test'
import { npmFindings, nugetFindings } from './dependency-audit.mjs'

function npmReport(severity, status = 0) {
  const counts = { info: 0, low: 0, moderate: 0, high: 0, critical: 0, total: 1 }
  counts[severity] = 1
  return { status, stdout: JSON.stringify({ auditReportVersion: 2, metadata: { vulnerabilities: counts },
    vulnerabilities: { example: { severity } } }) }
}

test('npm audit records lower severities and rejects critical and high even on a zero exit', () => {
  assert.deepEqual(npmFindings(npmReport('moderate')).packages, [{ name: 'example', severity: 'moderate' }])
  for (const severity of ['high', 'critical']) {
    assert.throws(() => npmFindings(npmReport(severity)), /Unsafe npm/)
    assert.throws(() => npmFindings(npmReport(severity, 1)), /Unsafe npm/)
  }
})

test('missing, inconsistent, malformed or unsuccessful audit results cannot pass', () => {
  for (const result of [{ error: new Error() }, { status: null }, { status: 1, stdout: 'bad json' },
    { status: 0, stdout: '{}' }, { status: 0, stdout: '{"auditReportVersion":2,"error":{}}' },
    npmReport('low', 1), npmReport('unknown')]) {
    assert.throws(() => npmFindings(result))
  }
  for (const mutation of [
    report => { report.metadata.vulnerabilities.high = -1 },
    report => { report.metadata.vulnerabilities.total = 0 },
    report => { report.vulnerabilities = {} },
    report => { report.vulnerabilities.example.severity = 'moderate' },
    report => { report.vulnerabilities.example.severity = 'critical' },
    report => { report.vulnerabilities.example.severity = 'unexpected' },
  ]) {
    const report = JSON.parse(npmReport('low').stdout)
    mutation(report)
    assert.throws(() => npmFindings({ status: 0, stdout: JSON.stringify(report) }))
  }
})

test('NuGet separates historical vulnerabilities and blocks unavailable audit sources for every graph', () => {
  assert.deepEqual(nugetFindings('clean', false), { historical: false, diagnostics: [] })
  for (const code of ['NU1901', 'NU1902', 'NU1903', 'NU1904']) {
    const message = `warning ${code}: advisory [/tmp/app.csproj]`
    assert.deepEqual(nugetFindings(message + '\n' + message, true).diagnostics, [code + ': advisory'])
    if (code === 'NU1903' || code === 'NU1904') assert.throws(() => nugetFindings(message, false), /audit failed/)
    else assert.equal(nugetFindings(message, false).diagnostics.length, 1)
  }
  for (const code of ['NU1900', 'NU1905', 'NU1999']) {
    for (const historical of [true, false]) assert.throws(() => nugetFindings(code, historical), /audit failed/)
  }
})
