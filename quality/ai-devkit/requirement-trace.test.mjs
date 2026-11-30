import assert from 'node:assert/strict'
import { createHash } from 'node:crypto'
import { execFileSync } from 'node:child_process'
import { mkdir, mkdtemp, readFile, realpath, rm, writeFile } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import test from 'node:test'
import { fileURLToPath } from 'node:url'
import { captureObligations, reviewBrief, verifyApplicationUpgrade, verifyCertificationReview, verifyPresentationInventory, verifyRequirementTrace } from '../../packaging/templates/content/infrastructure/ngb/requirement-trace.mjs'

const rule = { kind: 'interval-overlap', target: 'document:example.booking', key: 'resource' }
const capacity = { kind: 'capacity', target: 'report:example.activity', key: 'monthly' }

const capacityBudget = { operation: 'monthly activity', roles: ['report-reader'], concurrency: 1, repetitions: 1,
  samples: 1, p95Milliseconds: 500, maxQueries: 5, populations: { entries: 10 }, maxWorkingSetBytes: 250000000 }
const serverWorkflow = {
  actors: { reason: 'Internal integrity rule on a server operation.' },
  settlements: { reason: 'No balance is settled by this operation.' },
  orderedLines: { reason: 'This operation updates a single record.' },
}
const control = { operation: 'start', controlInput: { active: true }, expectedControl: { state: 'started' }, expectedReason: 'inactive' }

async function freezeSourceReview(root, rows) {
  await writeFile(join(root, 'ai/brief-review.json'), JSON.stringify(rows))
  return reviewBrief(root, true)
}

test('only an empty starter can use the legacy plan, even before obligations are captured', async t => {
  const root = await realpath(await mkdtemp(join(tmpdir(), 'ngb-trace-')))
  t.after(() => rm(root, { recursive: true, force: true }))
  await mkdir(join(root, 'ai'))
  const plan = { schemaVersion: 1, documents: [] }
  await verifyRequirementTrace(root, plan)
  await assert.rejects(verifyRequirementTrace(root, { ...plan, documents: [{ type: 'example.booking' }] }), /Use schema 2/)
  for (const file of ['business-obligations.json', 'business-obligations.lock.json', 'brief-sources.json', 'brief-context.json', 'requirement-trace.json', 'operation-review.json', 'brief-review.json', 'brief-review.lock.json']) {
    const path = join(root, 'ai', file)
    await writeFile(path, '{}')
    await assert.rejects(verifyRequirementTrace(root, plan), /Use schema 2/)
    await rm(path)
  }
})

test('captured scope and reporting obligations must agree with the live fields and integration evidence', async t => {
  const root = await realpath(await mkdtemp(join(tmpdir(), 'ngb-scope-trace-')))
  t.after(() => rm(root, { recursive: true, force: true }))
  await mkdir(join(root, 'ai'))
  const save = (file, value) => writeFile(join(root, 'ai', file), JSON.stringify(value))
  const source = 'document:example.allocation'
  const target = 'document:example.consume'
  const report = 'report:example.activity'
  const quote = 'Use the allocation of the named party and keep its original reporting group when confirming usage.'
  await writeFile(join(root, 'brief.md'), quote)
  await save('brief-sources.json', ['brief.md'])
  await freezeSourceReview(root, [{ id: 'usage', source: 'brief.md', quote, requires: [
    { kind: 'effective-prerequisite', target }, { kind: 'snapshot-stability', target },
  ] }])
  const fixture = [
    { kind: 'effective-prerequisite', key: 'allocation', target, expect: { source, owner: 'allocation', effectiveAt: 'confirmation' } },
    { kind: 'prerequisite-scope', key: 'beneficiary', target, expect: { source, prerequisite: 'allocation',
      consumerField: 'beneficiary', sourceField: 'owner', policy: 'same-owner', expectedBefore: [15, 0],
      expectedAfter: [15, 0], expectedReason: 'unfunded-party' } },
    { kind: 'snapshot-stability', key: 'classification', target, expect: { from: source, until: target,
      report, groupField: 'group', expected: [6, 0], freshExpected: [0, 6] } },
  ]
  const checks = fixture.map(({ kind, key, target }) => ({ kind, key, target }))
  const review = [
    { target: source, requirement: 'usage', operation: 'allocate', facts: [], reason: 'Establishes the initial allocation.' },
    { target, requirement: 'usage', operation: 'confirm', facts: [
      { kind: 'consumes', key: 'allocation', source, owner: 'allocation', effectiveAt: 'confirmation', editableOwner: false,
        withdrawable: false, position: 'eligibility' },
      { kind: 'snapshot', key: 'classification', from: source, until: target },
    ] },
  ]
  const obligation = { id: 'usage', source: 'brief.md', quote, effect: 'write', workflowReview: serverWorkflow, reasonOperations: [], proofs: fixture }
  await save('operation-review.json', review)
  await save('business-obligations.json', [obligation])
  const unchanged = { reason: 'This operation has no such rule.' }
  await save('requirement-trace.json', {
    requirements: [{ id: 'usage', source: 'brief.md', quote, checks }],
    documentRules: [
      { type: 'example.allocation', 'interval-overlap': unchanged, 'effective-prerequisite': unchanged, 'snapshot-stability': unchanged },
      { type: 'example.consume', 'interval-overlap': unchanged, 'effective-prerequisite': ['allocation'], 'snapshot-stability': ['classification'] },
    ],
  })
  const documents = (type, key) => ({ documentType: type, form: { sections: [{ rows: [{ fields: [
    { key, lookup: { kind: 'catalog', catalogType: 'example.party' } },
  ] }] }] } })
  const inventory = { documents: [documents('example.allocation', 'owner'), documents('example.consume', 'beneficiary')],
    reports: [{ reportCode: 'example.activity', dataset: { fields: [{ code: 'group', isGroupable: true },
      { code: 'source', lookup: { kind: 'document', documentTypes: ['example.consume'] } }] } }] }
  const plan = { schemaVersion: 2, surfaces: [source, target, report], documents: inventory.documents.map(doc => ({ type: doc.documentType })),
    requirements: [{ id: 'usage', cases: [] }], cases: [{ target: report, scenario: 'historical-classification' }], businessChecks: checks }
  const observations = fixture.map(entry => ({ proof: { ...entry, ...entry.expect } }))
  const verify = () => verifyRequirementTrace(root, plan, undefined, observations, inventory)
  await captureObligations(root, true)
  await verify()
  observations[2].proof.expected = [0, 6]
  await assert.rejects(verify(), /Unexpected observed expected/)
  observations[2].proof.expected = [6, 0]
  observations[1].proof.expectedReason = 'invalid-date'
  await assert.rejects(verify(), /Unexpected observed expectedReason/)
  await save('business-obligations.json', [{ ...obligation, proofs: fixture.filter(entry => entry.kind !== 'prerequisite-scope') }])
  await captureObligations(root, true)
  await assert.rejects(verify(), /Exercise the shared prerequisite reference/)
})

test('source bindings survive deletion of a declared check and preserve dated and memory requirements', async t => {
  const root = await realpath(await mkdtemp(join(tmpdir(), 'ngb-trace-')))
  t.after(() => rm(root, { recursive: true, force: true }))
  await mkdir(join(root, 'ai'))
  await verifyRequirementTrace(root, { schemaVersion: 1 })
  await writeFile(join(root, 'ai/operation-review.json'), JSON.stringify([{ target: rule.target,
    operation: 'post', requirement: 'exclusive', facts: [{ kind: 'exclusive', key: rule.key, correctable: false }] }]))
  await writeFile(join(root, 'ai/brief-sources.json'), JSON.stringify(['brief.md']))
  const quote = 'A resource can only be booked once in a given interval.'
  await writeFile(join(root, 'brief.md'), quote + '\nLimit the monthly report working set.')
  const plan = { schemaVersion: 2, documents: [{ type: 'example.booking' }],
    requirements: [{ id: 'exclusive', cases: [] }, { id: 'memory', cases: [] }],
    businessChecks: [rule, { ...capacity, budget: capacityBudget }] }
  const trace = {
    requirements: [
      { id: 'exclusive', source: 'brief.md', quote, checks: [rule] },
      { id: 'memory', source: 'brief.md', quote: 'Limit the monthly report working set.',
        checks: [{ ...capacity, workingSet: true }] },
    ],
    documentRules: [{ type: 'example.booking', 'interval-overlap': ['resource'],
      'effective-prerequisite': { reason: 'Booking establishes the first dated fact.' },
      'snapshot-stability': { reason: 'No mutable facts are copied at booking.' } }],
  }
  const save = source => writeFile(join(root, 'ai/requirement-trace.json'), JSON.stringify(source))
  await assert.rejects(verifyRequirementTrace(root, plan))
  await save(trace)
  const obligations = trace.requirements.map(({ id, source, quote, checks }) => ({ id, source, quote,
    effect: id === 'exclusive' ? 'write' : 'operations', ...(id === 'exclusive' ? { workflowReview: serverWorkflow } : {}),
    proofs: checks.map(({ kind, target, key }) => ({ kind, target, key, ...(kind === 'capacity' ? { budget: capacityBudget } : {}) })) }))
  await freezeSourceReview(root, [
    { id: 'exclusive', source: 'brief.md', quote, requires: [rule] },
    { id: 'memory', source: 'brief.md', quote: 'Limit the monthly report working set.', requires: [{ ...capacity, budget: capacityBudget }] },
  ])
  const obligationsPath = join(root, 'ai/business-obligations.json')
  await writeFile(obligationsPath, JSON.stringify(obligations))
  await captureObligations(root, false)
  await assert.rejects(verifyRequirementTrace(root, plan), /capture --apply/)
  await captureObligations(root, true)
  await verifyRequirementTrace(root, plan)
  await assert.rejects(verifyCertificationReview(root, plan), /independently reviewed digest/)
  const reviewLock = JSON.parse(await readFile(join(root, 'ai/brief-review.lock.json')))
  const previousPin = process.env.NGB_BRIEF_REVIEW_SHA256
  try {
    process.env.NGB_BRIEF_REVIEW_SHA256 = '0'.repeat(64)
    await assert.rejects(verifyCertificationReview(root, plan), /differs from its pinned digest/)
    process.env.NGB_BRIEF_REVIEW_SHA256 = reviewLock.sha256
    assert.equal((await verifyCertificationReview(root, plan)).briefReviewSha256, reviewLock.sha256)
  } finally {
    if (previousPin === undefined) delete process.env.NGB_BRIEF_REVIEW_SHA256
    else process.env.NGB_BRIEF_REVIEW_SHA256 = previousPin
  }
  const weakened = structuredClone(trace)
  weakened.requirements[0].quote = 'Limit the monthly report working set.'
  weakened.requirements[0].checks = []
  weakened.requirements[0].browserOnlyReason = 'Covered by search.'
  weakened.documentRules[0]['interval-overlap'] = { reason: 'Current state is sufficient.' }
  const searchOnly = { ...plan, businessChecks: plan.businessChecks.slice(1) }
  await save(weakened)
  await assert.rejects(verifyRequirementTrace(root, searchOnly), /original obligation/)
  weakened.requirements[0].quote = quote
  await save(weakened)
  await assert.rejects(verifyRequirementTrace(root, searchOnly), /Missing required server proof/)
  await writeFile(obligationsPath, JSON.stringify(obligations.slice(1)))
  await assert.rejects(verifyRequirementTrace(root, searchOnly), /Unreviewed brief text/)
  await writeFile(obligationsPath, JSON.stringify(obligations))
  await save(trace)
  await assert.rejects(verifyRequirementTrace(root, { ...plan, businessChecks: plan.businessChecks.slice(1) }), /Missing required/)
  await assert.rejects(verifyRequirementTrace(root, { ...plan, businessChecks: [rule, { ...capacity, budget: {} }] }), /reviewed capacity workload budget/)
  const withNamedTest = structuredClone(trace)
  withNamedTest.requirements[0].integrationTests = ['Example.BookingTests.Retry']
  await save(withNamedTest)
  await assert.rejects(verifyRequirementTrace(root, plan, new Set()), /Missing passed integration test/)
  await verifyRequirementTrace(root, plan, new Set(['Example.BookingTests.Retry']))
  await save({ ...trace, documentRules: [] })
  await assert.rejects(verifyRequirementTrace(root, plan), /every application document/)
  const classification = trace.documentRules[0]
  await save({ ...trace, documentRules: [{ ...classification, 'interval-overlap': { reason: 'Not needed.' } }] })
  await assert.rejects(verifyRequirementTrace(root, plan), /interval-overlap/)
  await save(trace)
  await writeFile(join(root, 'brief.md'), 'The original text changed.')
  await assert.rejects(verifyRequirementTrace(root, plan), /cited requirement/)
  await assert.rejects(verifyRequirementTrace(root, { schemaVersion: 1 }), /Use schema 2/)
})

test('runtime menu icons, dashboard proofs and selectable record identifiers are checked independently', () => {
  const menu = { label: 'Dashboard', icon: 'home',
    items: [{ code: 'example.home', route: '/home', label: 'Dashboard', icon: 'home' }] }
  const id = { code: 'source_id', dataType: 'uuid', lookup: { kind: 'document' } }
  const display = { code: 'source_display', isSelectable: true }
  const report = { reportCode: 'example.activity', dataset: { fields: [id, display] } }
  const inventory = { menuGroups: [menu], reports: [report] }
  const icons = ['home', 'file-text']
  const plan = { cases: [
    { target: 'navigation:example.home', outcomes: ['dashboard-home', 'dashboard-layout:desktop', 'dashboard-layout:mobile', 'business-calendar', 'dashboard-context'] },
    { target: 'report:example.activity', outcomes: ['report-reference:source_display'] },
  ] }
  verifyPresentationInventory(plan, inventory, icons)
  const localized = structuredClone(inventory)
  const localizedGroup = localized.menuGroups[0]
  localizedGroup.label = 'Übersicht'
  localizedGroup.items[0].label = localizedGroup.label
  localizedGroup.items[0].route = '/uebersicht'
  const dashboardPlan = { ...plan, workflows: { dashboards: ['daily-review'] } }
  verifyPresentationInventory(dashboardPlan, localized, icons)
  delete localizedGroup.items[0].icon
  assert.throws(() => verifyPresentationInventory(dashboardPlan, localized, icons), /Dashboard item icon/)
  for (const name of plan.cases[0].outcomes) {
    const changed = structuredClone(plan)
    changed.cases[0].outcomes = changed.cases[0].outcomes.filter(item => item !== name)
    assert.throws(() => verifyPresentationInventory(changed, inventory, icons))
  }
  for (const level of ['group', 'item']) {
    for (const icon of ['file-text', 'unsupported', null, undefined]) {
      const changed = structuredClone(inventory)
      const group = changed.menuGroups[0]
      const registration = level === 'group' ? group : group.items[0]
      if (icon === undefined) delete registration.icon
      else registration.icon = icon
      const message = icon === 'unsupported' ? `Unknown menu ${level} icon` : `Dashboard ${level} icon`
      assert.throws(() => verifyPresentationInventory(plan, changed, icons), new RegExp(message))
    }
  }
  for (const fields of [[{ ...id, isSelectable: true }], [{ ...id, isGroupable: true }, display]]) {
    assert.throws(() => verifyPresentationInventory(plan, { ...inventory,
      reports: [{ ...report, dataset: { fields } }] }, icons), /supporting ID/)
  }
  assert.throws(() => verifyPresentationInventory({ cases: plan.cases.slice(0, 1) }, inventory, icons), /visible reference/)
})

test('a reviewed baseline binds actual values, named tests, visual evidence and the complete recovery scope', async t => {
  const root = await realpath(await mkdtemp(join(tmpdir(), 'ngb-reviewed-')))
  t.after(() => rm(root, { recursive: true, force: true }))
  await mkdir(join(root, 'ai'))
  await writeFile(join(root, 'ai/operation-review.json'), '[]')
  const source = 'brief.md'
  const quote = 'Recover the closing balance, identity and attachments and display its period.'
  const requirement = { id: 'recovery', source, quote }
  const check = { kind: 'restore-rehearsal', target: 'navigation:example.overview', key: 'balance' }
  const stores = ['database', 'identity', 'attachments']
  const testName = 'Example.Recovery.RestoredAccount'
  const visual = { role: 'reader', target: check.target, scenario: 'navigation', outcome: 'dashboard-context' }
  const obligations = [{ ...requirement, effect: 'recovery', proofs: [{ ...check, stores, expect: { closingBalance: 25 } },
    { integrationTest: testName }, visual] }]
  const write = (name, value) => writeFile(join(root, name), JSON.stringify(value))
  await writeFile(join(root, source), quote)
  await write('ai/brief-sources.json', [source])
  await freezeSourceReview(root, [{ ...requirement, requires: [check, visual, { integrationTest: testName, expect: { balance: 25 } }] }])
  await write('ai/business-obligations.json', [{ ...requirement, effect: 'write', proofs: [visual] }])
  await assert.rejects(captureObligations(root, true), /persisted readback/)
  await write('ai/business-obligations.json', [{ ...requirement, effect: 'recovery', proofs: [{ integrationTest: testName }] }])
  await assert.rejects(captureObligations(root, true), /storage scope/)
  await write('ai/business-obligations.json', obligations)
  const trace = { documentRules: [], requirements: [{ ...requirement, checks: [check], integrationTests: [testName] }] }
  await write('ai/requirement-trace.json', trace)
  const cli = fileURLToPath(new URL('../../packaging/templates/content/infrastructure/ngb.mjs', import.meta.url))
  const capture = (...flags) => JSON.parse(execFileSync(process.execPath,
    [cli, 'ai', 'capture', '--app', root, '--format', 'json', ...flags], { encoding: 'utf8' }))
  const preview = capture()
  const recorded = capture('--apply')
  assert.deepEqual(preview.baseline, recorded.baseline)
  const baseline = await captureObligations(root, false)
  assert.deepEqual(recorded.baseline, baseline)
  const plan = { schemaVersion: 2, cases: [{ id: 'view', role: visual.role, target: visual.target, scenario: visual.scenario, outcomes: [visual.outcome] }],
    requirements: [{ id: requirement.id, cases: ['view'] }], documents: [], businessChecks: [{ ...check, stores }] }
  const passed = new Set([testName])
  const observed = [{ test: testName, proof: { ...check, closingBalance: 25 } }]
  const result = { test: testName, proof: { id: requirement.id, observed: { balance: 25 } } }
  const verify = (matrix, observations, results = [result]) => verifyRequirementTrace(root, matrix, passed, observations, undefined, results)
  await verify(plan, observed)
  for (const results of [[], [result, result], [{ ...result, test: 'Wrong.Test' }], [{ ...result, proof: { ...result.proof, id: 'other' } }]]) {
    await assert.rejects(verify(plan, observed, results), /one current-run observation/)
  }
  await assert.rejects(verify(plan, observed, [{ ...result, proof: { ...result.proof, observed: { balance: 0 } } }]), /observed business values/)
  await assert.rejects(verify(plan, []), /Unexpected observed/)
  await assert.rejects(verify(plan, [{ ...observed[0], proof: { ...check, closingBalance: 24 } }]), /closingBalance/)
  await assert.rejects(verify({ ...plan, cases: [] }, observed), /browser outcome/)
  await assert.rejects(verify({ ...plan, businessChecks: [{ ...check, stores: ['database'] }] }, observed), /recovery scope/)
  await write('ai/requirement-trace.json', { ...trace, requirements: [{ ...requirement, checks: [check] }] })
  await assert.rejects(verify(plan, observed), /required integration test/)
  const previous = process.env.NGB_OBLIGATIONS_SHA256
  try {
    process.env.NGB_OBLIGATIONS_SHA256 = baseline.baselineSha256
    await captureObligations(root, false)
    await writeFile(join(root, source), quote + '\nNew business condition.')
    await assert.rejects(captureObligations(root, true), /Unreviewed brief text/)
  } finally {
    if (previous === undefined) delete process.env.NGB_OBLIGATIONS_SHA256
    else process.env.NGB_OBLIGATIONS_SHA256 = previous
  }
})

test('initial capture identifies omitted text and fingerprints explicit context alongside requirements', async t => {
  const root = await realpath(await mkdtemp(join(tmpdir(), 'ngb-brief-')))
  t.after(() => rm(root, { recursive: true, force: true }))
  await mkdir(join(root, 'ai'))
  await writeFile(join(root, 'ai/operation-review.json'), '[]')
  const source = 'brief.md'
  const opening = 'Only active resources can start work.'
  const additional = '每项资源单独结算。'
  const heading = '# Operations'
  await writeFile(join(root, source), heading + '\n\n' + opening + '\n' + additional)
  const write = (file, data) => writeFile(join(root, 'ai', file), JSON.stringify(data))
  const obligation = { id: 'active', source, quote: opening, effect: 'write', workflowReview: serverWorkflow,
    proofs: [{ kind: 'state-invariant', target: 'catalog:example.resource', key: 'retire', expect: control }] }
  await write('business-obligations.json', [obligation])
  await write('brief-sources.json', [source])
  await write('brief-context.json', [{ source, quote: heading, reason: 'Section heading.' }])
  for (const apply of [false, true]) {
    await assert.rejects(captureObligations(root, apply), /brief.md:4: 每项资源/)
  }
  const lock = join(root, 'ai/business-obligations.lock.json')
  await assert.rejects(readFile(lock), { code: 'ENOENT' })
  const complete = [obligation, { id: 'scope', source, quote: additional, effect: 'read',
    proofs: [{ integrationTest: 'Example.Matchers.NeverMixResources' }] }]
  await write('business-obligations.json', complete)
  await freezeSourceReview(root, [
    { id: 'active', source, quote: opening, requires: [{ kind: 'state-invariant', target: 'catalog:example.resource', expect: { operation: 'start' } }] },
    { id: 'scope', source, quote: additional, requires: [{ integrationTest: 'Example.Matchers.NeverMixResources', expect: { firstBalance: 5, secondBalance: 7 } }] },
  ])
  const preview = await captureObligations(root, false)
  assert.deepEqual(await captureObligations(root, true), preview)
  await write('brief-context.json', [{ source, quote: heading, reason: 'Updated explanation.' }])
  await assert.rejects(captureObligations(root, false), /review-brief --apply/)
  await reviewBrief(root, true)
  assert.notEqual((await captureObligations(root, false)).baselineSha256, preview.baselineSha256)
  await write('brief-context.json', [{ source, quote: heading, reason: ' ' }])
  await assert.rejects(captureObligations(root, true), /exact context excerpt/)
  assert.deepEqual(JSON.parse(await readFile(lock, 'utf8')), preview)
})

test('capture checks each independently declared source before writing a lock', async t => {
  const root = await realpath(await mkdtemp(join(tmpdir(), 'ngb-appendix-')))
  t.after(() => rm(root, { recursive: true, force: true }))
  await mkdir(join(root, 'ai'))
  await writeFile(join(root, 'ai/operation-review.json'), '[]')
  const source = 'requirements.md'
  const appendix = 'limits.txt'
  const quote = 'Show the account position. The limits are specified in limits.txt.'
  const limit = 'Reject a withdrawal above the remaining balance.'
  const write = (name, value) => writeFile(join(root, 'ai', name), JSON.stringify(value))
  const reviewed = [{ id: 'position', source, quote, effect: 'read', proofs: [{ integrationTest: 'Example.Position' }] }]
  await writeFile(join(root, source), quote)
  await write('business-obligations.json', reviewed)
  await assert.rejects(captureObligations(root, true), /brief-sources.json/)
  for (const paths of [[], {}, [source, source.toUpperCase()], ['../limits.txt'], ['limits.json']]) {
    await write('brief-sources.json', paths)
    await assert.rejects(captureObligations(root, true))
  }

  await write('brief-sources.json', [source, appendix])
  await assert.rejects(captureObligations(root, true), /Missing declared brief source: limits.txt/)
  await writeFile(join(root, appendix), limit)
  await assert.rejects(captureObligations(root, true), /Unreviewed brief text at limits.txt/)
  await assert.rejects(readFile(join(root, 'ai/business-obligations.lock.json')), { code: 'ENOENT' })
  reviewed.push({ id: 'limits', source: appendix, quote: limit, effect: 'write', workflowReview: serverWorkflow,
    proofs: [{ kind: 'state-invariant', target: 'document:example.withdrawal', key: 'funds', expect: { operation: 'withdraw', controlInput: { amount: 2 }, expectedControl: { balance: 3 }, expectedReason: 'insufficient' } }] })
  await write('business-obligations.json', reviewed)
  await freezeSourceReview(root, [
    { id: 'position', source, quote, requires: [{ integrationTest: 'Example.Position', expect: { balance: 5 } }] },
    { id: 'limits', source: appendix, quote: limit, requires: [{ kind: 'state-invariant', target: 'document:example.withdrawal', expect: { operation: 'withdraw' } }] },
  ])
  const cli = fileURLToPath(new URL('../../packaging/templates/content/infrastructure/ngb.mjs', import.meta.url))
  const args = [cli, 'ai', 'capture', '--app', root, '--format', 'json']
  const baseline = JSON.parse(execFileSync(process.execPath, [...args, '--apply'], { encoding: 'utf8' })).baseline
  assert.deepEqual(Object.keys(baseline.sources), [source, appendix])
  const pinned = { ...process.env, NGB_OBLIGATIONS_SHA256: baseline.baselineSha256 }
  execFileSync(process.execPath, args, { env: pinned })
  await writeFile(join(root, appendix), limit + '\n')
  assert.throws(() => execFileSync(process.execPath, args, { env: pinned }), /Command failed/)
  await write('brief-sources.json', [source])
  await assert.rejects(captureObligations(root, true), /outside ai\/brief-sources.json/)
})

test('capture requires fixture values and a row-growth budget independent of the observed results', async t => {
  const root = await realpath(await mkdtemp(join(tmpdir(), 'ngb-fixture-')))
  t.after(() => rm(root, { recursive: true, force: true }))
  await mkdir(join(root, 'ai'))
  await writeFile(join(root, 'ai/operation-review.json'), '[]')
  const requirement = { id: 'position', source: 'brief.md', quote: 'Show the position for each resource.' }
  await writeFile(join(root, requirement.source), requirement.quote)
  const write = (name, data) => writeFile(join(root, 'ai', name), JSON.stringify(data))
  await write('brief-sources.json', [requirement.source])
  const target = 'report:example.position'
  const history = { kind: 'historical-cutoff', target, key: 'balance' }
  const growth = { kind: 'query-growth', target, key: 'resource-position' }
  const budget = { smallRows: 1, largeRows: 12, maxAdditionalQueries: 0 }
  const record = proofs => write('business-obligations.json', [{ ...requirement, effect: 'read', proofs }])
  for (const [kind, field] of [['report-export', 'expectedCells'], ['dated-withdrawal', 'expectedControl'],
    ['historical-cutoff', 'expected']]) {
    await record([{ ...history, kind, target: kind === 'dated-withdrawal' ? 'document:example.request' : target }])
    await assert.rejects(captureObligations(root, false), new RegExp('fixture expectation ' + field))
  }
  const fixture = { expected: 0, laterExpected: 7, timeZone: 'UTC' }
  const operation = 'GET /api/resource-position'
  const values = { valueFields: ['number'], operation }
  await record([{ ...history, expect: { expected: 0 } }])
  await assert.rejects(captureObligations(root, false), /laterExpected/)
  for (const [proof, error] of [
    [{ ...history, kind: 'xlsx-export', expect: { expectedCells: [7] } }, /Unknown server acceptance check: xlsx-export/],
    [{ ...history, kind: 'report-export', expect: { expectedCells: { total: 7 } } }, /populated business cell/],
    [{ ...history, expect: { expected: 0, laterExpected: 0, timeZone: 'UTC' } }, /observable effect/],
    [{ kind: 'dated-withdrawal', target: 'document:example.request', key: 'release',
      expect: { expectedControl: { source: null, consumer: null, balance: null } } }, /persisted lifecycle/],
  ]) {
    await record([proof])
    await assert.rejects(captureObligations(root, true), error)
  }
  await record([{ ...growth, budget }])
  await assert.rejects(captureObligations(root, false), /valueFields/)
  await freezeSourceReview(root, [{ ...requirement, requires: [history] }])
  await record([{ ...history, expect: { ...fixture, timeZone: null } }])
  await captureObligations(root, false)
  await write('operation-review.json', [{ target, operation, requirement: requirement.id,
    facts: [{ kind: 'rows', key: growth.key }] }])
  await record([{ ...history, expect: fixture }, { ...growth, budget, expect: values }])
  await captureObligations(root, true)
  await write('requirement-trace.json', { documentRules: [], requirements: [{ ...requirement, checks: [history, growth] }] })
  const plan = { schemaVersion: 2, requirements: [{ id: requirement.id, cases: [] }], surfaces: [target], cases: [], documents: [],
    businessChecks: [history, { ...growth, budget }] }
  await verifyRequirementTrace(root, plan, new Set(), [{ proof: { ...history, ...fixture } }, { proof: { ...growth, ...values } }])
  await assert.rejects(verifyRequirementTrace(root, plan, new Set(), [{ proof: { ...history, expected: 0, laterExpected: 1 } }]), /laterExpected/)
  plan.businessChecks[1].budget = { ...budget, maxAdditionalQueries: 5 }
  await assert.rejects(verifyRequirementTrace(root, plan), /reviewed query-growth/)
})

test('release upgrade evidence distinguishes an unavailable predecessor from a verified release pair', async t => {
  const root = await realpath(await mkdtemp(join(tmpdir(), 'ngb-release-baseline-')))
  t.after(() => rm(root, { recursive: true, force: true }))
  await mkdir(join(root, 'ai'))
  const path = join(root, 'ai/application-upgrade.json')
  const unavailable = { currentRelease: '2.0', previousRelease: null, reason: 'First release supported by this application.' }
  await assert.rejects(verifyApplicationUpgrade(root, []), /Declare the application release baseline/)
  await writeFile(path, JSON.stringify(unavailable))
  assert.deepEqual(await verifyApplicationUpgrade(root, []), { status: 'unavailable', ...unavailable })
  await assert.rejects(verifyApplicationUpgrade(root, [{}]), /conflict/)
  await writeFile(path, JSON.stringify({ ...unavailable, reason: ' ' }))
  await assert.rejects(verifyApplicationUpgrade(root, []), /Explain/)

  const manifest = '{"release":"1.0"}'
  const digest = createHash('sha256').update(manifest).digest('hex')
  const entry = { currentRelease: '2.0', previousRelease: '1.0', sourceManifest: 'release.json',
    sourceManifestSha256: digest, test: 'ReleaseTests.ReopensOriginal' }
  const proof = { currentRelease: '2.0', previousRelease: '1.0', sourceManifestSha256: digest,
    recordId: 'record-7', reopenedId: 'record-7', seedStatus: 201, readStatus: 200, before: { quantity: 7 }, after: { quantity: 7 } }
  await writeFile(join(root, entry.sourceManifest), manifest)
  await writeFile(path, JSON.stringify(entry))
  const observation = { test: entry.test, proof }
  assert.deepEqual(await verifyApplicationUpgrade(root, [observation]), { status: 'verified', ...entry, recordId: proof.recordId })
  await assert.rejects(verifyApplicationUpgrade(root, []), /one release upgrade observation/)
  await assert.rejects(verifyApplicationUpgrade(root, [observation, observation]), /one release upgrade observation/)
  await assert.rejects(verifyApplicationUpgrade(root, [{ test: 'Other', proof }]), /different test/)
  for (const change of [{ previousRelease: '0.9' }, { readStatus: 404 }, { reopenedId: 'record-2' },
    { before: {} }, { after: { quantity: 8 } }]) {
    await assert.rejects(verifyApplicationUpgrade(root, [{ ...observation, proof: { ...proof, ...change } }]))
  }
  await writeFile(join(root, entry.sourceManifest), manifest + '\n')
  await assert.rejects(verifyApplicationUpgrade(root, [observation]), /pinned digest/)
})

test('frozen staff actions and settlement inventory survive plan omissions and administrator substitution', async t => {
  const root = await realpath(await mkdtemp(join(tmpdir(), 'ngb-staff-')))
  t.after(() => rm(root, { recursive: true, force: true }))
  await mkdir(join(root, 'ai'))
  const save = (path, json) => writeFile(join(root, 'ai', path), JSON.stringify(json))
  const target = 'document:example.invoice'
  const action = { target, scenario: 'settlement', outcome: 'reopened-balance', role: 'cashier' }
  const source = 'brief.md'
  const quote = 'The cashier settles an issued record and can reopen its balance.'
  const workflowReview = { ...serverWorkflow, actors: [action], settlements: [target] }
  const state = { kind: 'state-invariant', target, key: 'balance', expect: { operation: 'settle', controlInput: { amount: 5 },
    expectedControl: { balance: 0 }, expectedReason: 'already-settled' } }
  const obligation = { id: 'settle', source, quote, effect: 'write', proofs: [action, state], workflowReview }
  await writeFile(join(root, source), quote)
  await save('brief-sources.json', [source])
  await save('operation-review.json', [])
  await save('requirement-trace.json', { documentRules: [], requirements: [{ id: 'settle', source, quote,
    checks: [], browserOnlyReason: 'The cashier posts and reopens the record.' }] })
  const capture = async item => {
    await save('business-obligations.json', [item])
    return captureObligations(root, true)
  }
  const plan = { schemaVersion: 2, documents: [], businessChecks: [], workflows: { settlements: ['settle'] },
    requirements: [{ id: 'settle', cases: ['cashier-post'] }],
    cases: [{ id: 'cashier-post', target, scenario: action.scenario, role: action.role, outcomes: [action.outcome] }] }
  await freezeSourceReview(root, [{ id: 'settle', source, quote, requires: [action] }])
  await capture(obligation)
  const verify = () => verifyRequirementTrace(root, plan)
  // The public operation review separately requires a paginated history for settlement cases.
  plan.cases[0].scenario = 'access'
  await assert.rejects(verify(), /Missing required browser outcome/)
  plan.cases[0].scenario = 'settlement'
  await assert.rejects(verify(), /history page boundary/)
  await save('operation-review.json', [{ requirement: 'settle', operation: 'history', target, facts: [{ kind: 'history-total', key: 'balance' }] }])
  const history = { kind: 'paged-total', target, key: 'balance', expect: { operation: 'history', pageLimit: 2, expectedTotals: [8, 5, 0] } }
  obligation.proofs.push(history)
  await capture(obligation)
  const checks = [state, history].map(({ kind, key, target }) => ({ kind, key, target }))
  plan.businessChecks.push(...checks)
  plan.surfaces = [target]
  await save('requirement-trace.json', { documentRules: [], requirements: [{ id: 'settle', source, quote, checks }] })
  await verify()
  plan.cases[0].role = 'ngb-admin'
  await assert.rejects(verify(), /under role cashier/)
  plan.workflows.settlements = []
  await assert.rejects(verify(), /settlements classified/)
  await assert.rejects(capture({ ...obligation, workflowReview: undefined }), /Review business actors/)
  await assert.rejects(capture({ ...obligation, workflowReview: { ...workflowReview, actors: [{ ...action, target: 'document:other' }] } }), /reviewed role, target/)
  await assert.rejects(capture({ ...obligation, workflowReview: { ...workflowReview, settlements: { reason: 'No payment.' } } }), /settlement target/)
  await assert.rejects(capture({ ...obligation, workflowReview: { ...workflowReview, orderedLines: [target] } }), /ordered-line/)
  await assert.rejects(capture({ ...obligation, workflowReview: { ...workflowReview, actors: [{ ...action, role: 'ngb-admin' }] } }), /administrator responsibility/)
})

test('a refusal cannot replace the independently frozen input, ordered output and downstream result', async t => {
  const root = await realpath(await mkdtemp(join(tmpdir(), 'ngb-line-obligation-')))
  t.after(() => rm(root, { recursive: true, force: true }))
  await mkdir(join(root, 'ai'))
  const save = (path, json) => writeFile(join(root, 'ai', path), JSON.stringify(json))
  const target = 'document:example.order'
  const source = 'brief.md'
  const quote = 'Keep repeated lines separate in the stated order and use the first price for the first selection.'
  const inputLines = [{ item: 'A', price: 5 }, { item: 'A', price: 7 }]
  const expect = { operation: 'confirm', keyField: 'item', inputLines, expectedLines: inputLines, expectedEffect: { firstPrice: 5 } }
  const workflowReview = { ...serverWorkflow, orderedLines: [target] }
  const check = { kind: 'ordered-lines', target, key: 'selection' }
  const rule = { id: 'first', source, quote, effect: 'write', workflowReview }
  const capture = async proofs => {
    await save('business-obligations.json', [{ ...rule, proofs }])
    return captureObligations(root, true)
  }
  await writeFile(join(root, source), quote)
  await save('brief-sources.json', [source])
  await save('operation-review.json', [])
  await freezeSourceReview(root, [{ id: rule.id, source, quote, requires: [check] }])
  const refusal = { kind: 'state-invariant', key: 'backdated', target }
  await assert.rejects(capture([refusal]), /independent fixture expectation/)
  await assert.rejects(capture([{ ...refusal, expect: control }]), /ordered-line operation/)
  await capture([{ ...check, expect }])
  await save('requirement-trace.json', { documentRules: [], requirements: [{ id: rule.id, source, quote, checks: [check] }] })
  const plan = { schemaVersion: 2, documents: [], surfaces: [target], businessChecks: [check],
    requirements: [{ id: rule.id, cases: [] }], cases: [] }
  const verify = changes => verifyRequirementTrace(root, plan, undefined, [{ proof: { ...check, ...expect, ...changes } }])
  await verify({})
  await assert.rejects(verify({ inputLines: inputLines.slice(1) }), /observed inputLines/)
  await assert.rejects(verify({ expectedLines: inputLines.toReversed() }), /observed expectedLines/)
  await assert.rejects(verify({ expectedEffect: { firstPrice: 7 } }), /observed expectedEffect/)
})

test('capture compares every source clause with an earlier independent review, including when an unrelated test passes', async t => {
  const root = await realpath(await mkdtemp(join(tmpdir(), 'ngb-source-first-')))
  t.after(() => rm(root, { recursive: true, force: true }))
  await mkdir(join(root, 'ai'))
  const save = (path, value) => writeFile(join(root, 'ai', path), JSON.stringify(value))
  const source = 'requirements.md'
  const order = 'document:example.order'
  const invoice = 'document:example.invoice'
  const report = 'report:example.activity'
  const lineRule = { kind: 'ordered-lines', target: order }
  const settlement = { role: 'cashier', scenario: 'settlement', outcome: 'reopened-balance', target: invoice }
  const load = { kind: 'capacity', target: report, budget: { concurrency: 10, repetitions: 3 } }
  const rows = [
    { id: 'order', source, quote: 'Keep repeat item lines in order and allocate the first amount first.', requires: [lineRule] },
    { id: 'staff', source, quote: 'Кассир проводит платёж и повторно открывает счёт для проверки остатка.', requires: [settlement] },
    { id: 'load', source, quote: 'Ten staff use the report simultaneously in each of three separate runs.', requires: [load] },
  ]
  await writeFile(join(root, source), rows.map(row => row.quote).join('\n'))
  await save('brief-sources.json', [source])
  await save('brief-review.json', rows)
  const cli = fileURLToPath(new URL('../../packaging/templates/content/infrastructure/ngb.mjs', import.meta.url))
  const args = [cli, 'ai', 'review-brief', '--app', root, '--format', 'json']
  const preview = JSON.parse(execFileSync(process.execPath, args))
  await assert.rejects(readFile(join(root, 'ai/brief-review.lock.json')), { code: 'ENOENT' })
  const independentlyReviewed = JSON.parse(execFileSync(process.execPath, [...args, '--apply']))
  assert.deepEqual(preview.review, independentlyReviewed.review)

  const scope = key => ({ ...serverWorkflow, ...key })
  const inputLines = [{ item: 'A', value: 2 }, { item: 'A', value: 3 }]
  const correct = [
    { effect: 'write', workflowReview: scope({ orderedLines: [order] }), proofs: [{ ...lineRule, key: 'lines',
      expect: { operation: 'confirm', keyField: 'item', inputLines, expectedLines: inputLines, expectedEffect: { first: 2 } } }] },
    { effect: 'read', workflowReview: scope({ actors: [settlement], settlements: [invoice] }), proofs: [settlement] },
    { effect: 'operations', proofs: [{ ...load, key: 'summary', budget: { ...capacityBudget, ...load.budget, samples: 10 } }] },
  ]
  const named = { integrationTest: 'Example.CatalogTests.BlankName' }
  const unrelated = { effect: 'write', workflowReview: serverWorkflow, proofs: [{ kind: 'state-invariant', key: 'name',
    target: 'catalog:example.equipment', expect: control }] }
  const submit = async specs => {
    await save('business-obligations.json', rows.map(({ id, source, quote }, index) => ({ id, source, quote, ...specs[index] })))
    return captureObligations(root, true)
  }
  await save('operation-review.json', [])
  await submit(correct)
  const lock = join(root, 'ai/business-obligations.lock.json')
  const previous = await readFile(lock, 'utf8')
  for (const [index, weak] of [
    [0, unrelated], [1, { effect: 'read', proofs: [named] }], [2, { effect: 'operations', proofs: [named] }],
    [2, { ...correct[2], proofs: [{ ...correct[2].proofs[0], budget: { ...capacityBudget, concurrency: 10, repetitions: 1 } }] }],
    [1, { effect: 'read', workflowReview: scope({ actors: [{ ...settlement, role: 'supervisor' }], settlements: [invoice] }),
      proofs: [{ ...settlement, role: 'supervisor' }] }],
  ]) {
    await assert.rejects(submit(correct.with(index, weak)), new RegExp('Missing independently reviewed evidence for ' + rows[index].id))
    assert.equal(await readFile(lock, 'utf8'), previous)
  }
  await save('brief-review.json', rows.map(row => ({ ...row, requires: [named] })))
  await assert.rejects(reviewBrief(root, true), /Missing required field|business values/)
  await save('brief-review.json', rows.map(row => row.id === 'order' ? { ...row, requires: [{ ...named, expect: { first: 2 } }] } : row))
  await assert.rejects(submit(correct), /review-brief --apply/)
  const pinned = { ...process.env, NGB_BRIEF_REVIEW_SHA256: independentlyReviewed.review.sha256 }
  assert.throws(() => execFileSync(process.execPath, [...args, '--apply'], { env: pinned }), /Command failed/)
  assert.equal(await readFile(lock, 'utf8'), previous)
  assert.deepEqual(JSON.parse(await readFile(join(root, 'ai/brief-review.lock.json'))), independentlyReviewed.review)
})
