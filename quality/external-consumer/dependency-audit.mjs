import assert from 'node:assert/strict'

export function npmFindings(result) {
  assert.ok(!result.error && [0, 1].includes(result.status), 'npm audit did not complete.')
  const report = JSON.parse(result.stdout)
  assert.ok(report.auditReportVersion === 2 && !report.error, 'Missing npm audit data.')
  const counts = report.metadata.vulnerabilities
  const levels = ['info', 'low', 'moderate', 'high', 'critical']
  assert.ok(levels.every(key => Number.isSafeInteger(counts[key]) && counts[key] >= 0))
  assert.equal(counts.total, levels.reduce((total, key) => total + counts[key], 0))
  const packages = Object.entries(report.vulnerabilities).map(([name, issue]) => {
    assert.ok(levels.includes(issue.severity))
    return { name, severity: issue.severity }
  })
  assert.equal(packages.length, counts.total, 'Incomplete npm advisory list.')
  for (const level of levels) {
    assert.equal(packages.filter(item => item.severity === level).length, counts[level],
      `Inconsistent npm advisory count for ${level}.`)
  }
  const blocking = packages.filter(item => ['high', 'critical'].includes(item.severity))
  assert.ok(!blocking.length && !counts.high && !counts.critical, `Unsafe npm dependencies: ${JSON.stringify(blocking)}`)
  assert.equal(result.status, 0, 'npm audit failed.')
  return { counts, packages }
}

export function nugetFindings(output, historical) {
  const diagnostics = [...new Set(output.split(/\r?\n/).filter(line => /\bNU19\d\d\b/.test(line))
    .map(line => line.slice(line.indexOf('NU19')).split(' [')[0]))]
  const blocking = diagnostics.filter(line => !/^NU190[12]\b/.test(line)
    && !(historical && /^NU190[34]\b/.test(line)))
  assert.equal(blocking.length, 0, `NuGet dependency audit failed: ${blocking.join('\n')}`)
  return { historical, diagnostics }
}
