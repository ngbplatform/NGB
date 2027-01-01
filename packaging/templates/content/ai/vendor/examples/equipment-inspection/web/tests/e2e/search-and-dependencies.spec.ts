import { randomUUID } from 'node:crypto'
import { expect, type Page } from '@playwright/test'
import { test } from './browser'
import { acceptanceProbe } from './acceptance'
import { completeInspectionPayload } from './inspection-post'

test.use({ timezoneId: 'America/New_York' })

async function signIn(page: Page, username = 'administrator') {
  const origin = process.env.NGB_EXAMPLE_ORIGIN!
  const access = page.waitForRequest(request => request.url() === `${origin}/api/security/me/access`)
  await page.goto(origin)
  await page.locator('input[name="username"]').fill(username)
  await page.locator('input[name="password"]').fill(process.env.NGB_EXAMPLE_PASSWORD!)
  await page.locator('button[type="submit"], input[type="submit"]').first().click()
  await expect(page.getByTestId('site-shell')).toBeVisible({ timeout: 30000 })
  return { origin, headers: { Authorization: (await (await access).allHeaders()).authorization } }
}

async function seed(page: Page) {
  const session = await signIn(page)
  const send = async (path: string, data: unknown) => {
    const response = await page.request.post(`${session.origin}${path}`, {
      headers: { ...session.headers, 'Idempotency-Key': randomUUID() }, data,
    })
    expect(response.ok(), await response.text()).toBe(true)
    return response.json()
  }
  const name = `Precision bench ${randomUUID().slice(0, 8)}`
  const code = `EQ-${randomUUID().slice(0, 8)}`
  const equipment = await send('/api/catalogs/example.equipment', { fields: { display: name, equipment_code: code } })
  const inspect = async (result: string) => {
    const document = await send('/api/documents/example.inspection', completeInspectionPayload(equipment.id, result))
    const path = `/api/documents/example.inspection/${document.id}`
    const state = await (await page.request.get(`${session.origin}${path}/editor-state`, { headers: session.headers })).json()
    await send(`${path}/actions/post`, { expectedVersion: state.documentVersion })
    return document
  }
  const document = await inspect('Safety check passed')
  return { ...session, equipment, document, name, code, inspect, send }
}

async function search(page: Page, value: string) {
  await expect(page.getByRole('button', { name: /Search pages, records, reports/ })).toBeVisible()
  await page.keyboard.press('ControlOrMeta+k')
  const input = page.getByRole('dialog').getByRole('combobox')
  await input.fill(value)
  return page.getByRole('dialog')
}

test('a catalog drawer shows the selected record name and runs its standard actions', async ({ page, context }) => {
  const { origin, headers } = await signIn(page)
  const path = '/catalogs/example.equipment'
  const name = `Workshop bench ${randomUUID()}`
  const created = await page.request.post(`${origin}/api${path}`, {
    headers,
    data: { fields: { display: name } },
  })
  expect(created.ok(), await created.text()).toBe(true)
  const { id } = await created.json()

  await page.goto(`${origin}${path}?search=${encodeURIComponent(name)}`)
  await page.getByText(name, { exact: true }).click()
  const header = page.getByTestId('drawer-header')
  await expect(header.getByRole('heading', { name: 'Equipment', exact: true })).toBeVisible()
  await expect(header.getByText(name, { exact: true })).toBeVisible()

  await context.grantPermissions(['clipboard-read', 'clipboard-write'], { origin })
  await header.getByRole('button', { name: 'Share link', exact: true }).click()
  await expect.poll(() => page.evaluate(() => navigator.clipboard.readText())).toBe(`${origin}${path}?panel=edit&id=${id}`)

  await header.getByRole('button', { name: 'Audit log', exact: true }).click()
  const audit = page.getByRole('dialog', { name: 'Audit Log', exact: true })
  await expect(audit.getByRole('cell', { name, exact: true })).toBeVisible()
  await audit.getByRole('button', { name: 'Close', exact: true }).click()

  await header.getByRole('button', { name: 'Mark for deletion', exact: true }).click()
  const confirmation = page.getByRole('dialog', { name: 'Mark for deletion?', exact: true })
  await confirmation.getByRole('button', { name: 'Cancel', exact: true }).click()

  await header.getByRole('button', { name: 'Open full page', exact: true }).click()
  await expect(page).toHaveURL(url => url.pathname === `${path}/${id}`)
  await expect(page.getByRole('textbox', { name: 'Equipment name', exact: true })).toHaveValue(name)
})

for (const mode of ['page', 'drawer'] as const) {
  test(`Print from the ${mode} opens a separate clean preview and preserves the working draft`, async ({ page }, info) => {
    const proof = await acceptanceProbe(page, info)
    const data = await seed(page)
    const type = 'example.inspection'
    const result = 'Saved inspection result'
    const display = mode === 'page' ? 'Workshop safety inspection' : undefined
    const draft = await data.send('/api/documents/' + type, {
      fields: { display, equipment_id: data.equipment.id, result },
    })
    const metadata = await page.request.get(data.origin + '/api/documents/' + type + '/metadata', { headers: data.headers })
    expect(metadata.ok()).toBe(true)
    const title = display ?? [(await metadata.json()).displayName, draft.number].filter(Boolean).join(' ')
    const path = '/documents/' + type
    const target = mode === 'page' ? path + '/' + draft.id : path + '?panel=edit&id=' + draft.id
    await page.goto(data.origin + target)
    const field = page.locator('[data-validation-key="result"] input, [data-validation-key="result"] textarea').first()
    await field.fill('Unfinished revision')
    await proof.outcome('printed-sheet', checks => checks.documentPrint(type, draft.id, title, [result, data.name]))
    await expect(field).toHaveValue('Unfinished revision')
    await proof.finish('inspection-print-' + mode, 'ngb-admin')
  })
}

test('a failed quote retries with the same inputs and persists its calculated amount on reopening', async ({ page }, info) => {
  const proof = await acceptanceProbe(page, info)
  const { origin, headers } = await signIn(page)
  const type = 'example.equipment-service'
  const endpoint = origin + '/api/documents/' + type
  const create = async (display: string, amount: number) => {
    const response = await page.request.post(endpoint, { headers, data: { fields: { display, hours: 1, amount } } })
    expect(response.ok(), await response.text()).toBe(true)
    return (await response.json()).id as string
  }
  const source = await create('Standard service estimate', 12.45)
  const draft = await create('Quoted service draft', 1)
  await page.goto(origin + '/tests/e2e/fixtures/quoted-service.html?' + new URLSearchParams({ source, draft }))
  const date = page.getByLabel('Pricing date')
  await date.fill('2026-04-07')
  await page.getByRole('button', { name: 'Add line' }).click()
  const quantity = page.getByRole('spinbutton', { name: 'Quantity' })
  await quantity.fill('3')
  const item = page.getByRole('button', { name: 'Item', exact: true })
  await item.click()
  const url = endpoint + '/' + source
  await page.route(url, route => route.fulfill({ status: 503, json: { title: 'Temporary quote failure' } }), { times: 1 })
  const failed = page.waitForResponse(url)
  await page.getByRole('option', { name: 'Standard service', exact: true }).click()
  const save = page.getByRole('button', { name: 'Save estimate' })
  await expect(save).toBeDisabled()
  const storedField = page.locator('[data-validation-key="amount"] input').first()
  await proof.outcome('persisted-retry:' + type, async checks => {
    await checks.currentRetry(await failed, page.getByRole('status'), page.getByRole('button', { name: 'Retry price' }),
      item.getByText('Standard service', { exact: true }), 'Standard service', page.getByText('3735', { exact: true }),
      '3735', 'Price unavailable. Retry the calculation.')
    await expect(quantity).toHaveValue('3')
    await expect(date).toHaveValue('2026-04-07')
    await checks.saveRetriedDraft(type, draft, save, ['fields', 'amount'], 37.35, storedField, '37.35')
  })
  await proof.finish('service-quote-retry', 'ngb-admin')
})

test('the revised pricing date persists through posting for an automatic price and a manual override', async ({ page }, info) => {
  const proof = await acceptanceProbe(page, info)
  const { origin, equipment, send, headers } = await seed(page)
  const type = 'example.equipment-service'
  const endpoint = '/api/documents/' + type
  const create = (display: string, amount: number) => send(endpoint, {
    fields: { display, hours: 1, amount, condition: 'Ready', equipment_id: equipment.id },
  })
  const priceList = 'Service rate ' + equipment.id
  const before = '2026-04-07'
  const after = '2026-04-09'
  const original = await create(priceList + ' ' + before, 12)
  const revised = await create(priceList + ' ' + after, 19)
  for (const manual of [false, true]) {
    const draft = await create('Scheduled service', 1)
    const date = page.getByLabel('Pricing date')
    const params = new URLSearchParams({ source: original.id, priceList, draft: draft.id })
    await page.goto(origin + '/tests/e2e/fixtures/quoted-service.html?' + params)
    await date.fill(before)
    await page.getByRole('button', { name: 'Add line' }).click()
    await page.getByRole('button', { name: 'Item', exact: true }).click()
    await page.getByRole('option', { name: 'Standard service', exact: true }).click()
    const agreed = page.getByTitle('Agreed price (cents)')
    const reason = 'Approved service credit'
    if (manual) {
      await expect(agreed).toHaveValue('1200')
      await page.getByTitle('Discount reason').fill(reason)
      await agreed.fill('950')
    } else {
      await proof.outcome('preview', checks => checks.value(agreed, '1200'))
    }
    const outcome = manual ? 'posted-override:' + type : 'revised-price'
    await proof.outcome(outcome, checks => checks.postRevisedPrice({
      type, id: draft.id,
      quote: {
        method: 'GET', path: endpoint, expected: 19,
        readAmount: async response => {
          expect(new URL(response.url()).searchParams.get('search')).toBe(priceList + ' ' + after)
          const { items } = await response.json()
          expect(items).toHaveLength(1)
          expect(items[0].id).toBe(revised.id)
          return items[0].payload.fields.amount
        },
      },
      date: { input: date, before, after, path: ['payload', 'fields', 'pricing_date'], stored: after },
      amount: { field: agreed, before: manual ? '950' : '1200', after: manual ? '950' : '1900',
        path: ['payload', 'fields', 'amount'], expected: manual ? 9.5 : 19 },
      override: manual ? { reasonPath: ['payload', 'fields', 'adjustment_reason'], reason,
        listPath: ['payload', 'fields', 'quoted_amount'], listPrice: 19 } : undefined,
      changeDate: () => date.fill(after),
      save: page.getByRole('button', { name: 'Save estimate' }),
      post: () => page.getByRole('button', { name: 'Post', exact: true }).click(),
    }))
    if (!manual) {
      const path = '/documents/' + type + '/' + draft.id
      const response = await page.request.get(origin + endpoint + '/' + draft.id, { headers })
      expect(response.ok()).toBe(true)
      const posted = await response.json()
      await proof.outcome('date-change', async checks => {
        await checks.record(path, draft.id)
        expect(posted.payload.fields.pricing_date).toBe(after)
      })
      await proof.outcome('posted', checks => checks.text(page.getByText('Posted', { exact: true }).first(), 'Posted'))
      await proof.outcome('snapshot', async checks => {
        await checks.record(path, draft.id)
        expect(posted.payload.fields.amount).toBe(19)
        expect(posted.payload.fields.quoted_amount).toBe(19)
      })
    }
  }
  await proof.finish('service-revised-price', 'ngb-admin')
})

test('Document Flow shows both derivations and opens the original document from the grandchild', async ({ page }, info) => {
  const proof = await acceptanceProbe(page, info)
  const data = await seed(page)
  const path = '/api/documents/example.inspection'
  async function action(id: string, code: string) {
    const state = await page.request.get(`${data.origin}${path}/${id}/editor-state`, { headers: data.headers })
    expect(state.ok()).toBe(true)
    return data.send(`${path}/${id}/actions/${code}`, { expectedVersion: (await state.json()).documentVersion })
  }
  const original = data.document.id
  const child = (await action(original, 'example.reinspect')).createdDocument.id
  const saved = await page.request.put(`${data.origin}${path}/${child}`, {
    headers: data.headers, data: completeInspectionPayload(data.equipment.id, 'Second check'),
  })
  expect(saved.ok()).toBe(true)
  await action(child, 'post')
  const leaf = (await action(child, 'example.reinspect')).createdDocument.id
  const graph = page.waitForResponse(response => new URL(response.url()).pathname === `${path}/${leaf}/graph`)
  await proof.outcome('linked-chain', checks => checks.flow('example.inspection', leaf, [
    { from: leaf, to: child, code: 'created_from' }, { from: child, to: original, code: 'created_from' },
  ]))
  const nodes: { entityId: string, title: string }[] = (await (await graph).json()).nodes
  const source = nodes.find(node => node.entityId === original)!
  await page.getByRole('button', { name: source.title, exact: true }).click()
  await proof.outcome('linked-target', checks => checks.record(`/documents/example.inspection/${original}`, original))
  await proof.finish('inspection-related-chain', 'ngb-admin')
})

test('filtered report reconciles to its seeded records and excludes a second group', async ({ page }, info) => {
  const proof = await acceptanceProbe(page, info)
  const data = await seed(page)
  const unrelated = await data.send('/api/catalogs/example.equipment', { fields: { display: 'Other group' } })
  const other = await data.send('/api/documents/example.inspection', completeInspectionPayload(unrelated.id, 'Other check'))
  const path = `/api/documents/example.inspection/${other.id}`
  const state = await page.request.get(`${data.origin}${path}/editor-state`, { headers: data.headers })
  await data.send(`${path}/actions/post`, { expectedVersion: (await state.json()).documentVersion })
  const code = 'example.inspection-summary'
  const day = new Date().toISOString().slice(0, 10)
  const parameters = { from_utc: day, to_utc: day }
  const filters = { equipment_id: { value: [data.equipment.id], includeDescendants: false } }
  const ctx = Buffer.from(JSON.stringify({ reportCode: code, request: { parameters, filters, limit: 50 } })).toString('base64url')
  const execution = page.waitForResponse(response => new URL(response.url()).pathname === `/api/reports/${code}/execute`)
  await page.goto(`${data.origin}/reports/${code}?ctx=${ctx}`)
  const response = await execution
  await proof.outcome('period', checks => checks.reportScope(response, code, parameters, filters))
  const sheet = page.getByTestId('report-sheet-table')
  await proof.outcome('figures', async checks => {
    await checks.figure(sheet.getByRole('row').last().getByRole('cell').last(), '1')
    await checks.count(sheet.getByText('Other check', { exact: true }), 0)
  })
  await sheet.getByRole('row').last().click()
  await proof.finish('inspection-filtered-figures', 'ngb-admin')
})

test('a source selected on a manual draft creates, replaces and clears its visible relationship', async ({ page }, info) => {
  const proof = await acceptanceProbe(page, info)
  const data = await seed(page)
  const type = 'example.inspection'
  const createSource = async (label: string) => {
    const display = `${label} ${randomUUID().slice(0, 8)}`
    const source = await data.send(`/api/documents/${type}`, {
      fields: { display, equipment_id: data.equipment.id, result: label },
    })
    return { id: source.id as string, number: source.number as string, display }
  }
  const first = await createSource('Initial review')
  const second = await createSource('Replacement review')
  const selector = page.locator('[data-validation-key="source_inspection_id"]')
  const select = async (query: string, display: string) => {
    await selector.getByRole('combobox').fill(query)
    await page.getByRole('option', { name: display, exact: true }).click()
  }
  const save = async (method: string, path: string) => {
    const saved = page.waitForResponse(response => response.request().method() === method && new URL(response.url()).pathname === path)
    await page.getByRole('button', { name: 'Save', exact: true }).click()
    const response = await saved
    expect(response.ok()).toBe(true)
    return response.json()
  }
  await page.goto(`${data.origin}/documents/${type}/new`)
  await select(first.number, first.display)
  const draft = await save('POST', `/api/documents/${type}`)
  const path = `/documents/${type}/${draft.id}`
  await proof.outcome('reference:source_inspection_id', checks => checks.reference(
    type, draft.id, 'source_inspection_id', [first.id], 'based_on',
  ))
  const openEditor = () => page.goto(`${data.origin}${path}`)
  await openEditor()
  await select(second.display, second.display)
  await save('PUT', `/api${path}`)
  await proof.outcome('linked-records', async checks => {
    await checks.flow(type, draft.id, [{ from: draft.id, to: second.id, code: 'based_on' }])
    await checks.count(page.getByRole('button', { name: first.display, exact: true }), 0)
  })
  await page.getByRole('button', { name: second.display, exact: true }).click()
  await proof.outcome('linked-target', checks => checks.record(`/documents/${type}/${second.id}`, second.id))
  await openEditor()
  await selector.getByRole('button', { name: 'Clear', exact: true }).click()
  await save('PUT', `/api${path}`)
  const loaded = page.waitForResponse(response => new URL(response.url()).pathname === `/api${path}/graph`)
  await page.goto(`${data.origin}${path}/flow`)
  const graph = await (await loaded).json()
  expect(graph.edges).toHaveLength(0)
  expect(graph.nodes.map((node: { entityId: string }) => node.entityId)).toEqual([draft.id])
  await proof.outcome('cleared-reference', checks => checks.count(page.getByRole('button', { name: second.display, exact: true }), 0))
  await proof.finish('inspection-manual-source', 'ngb-admin')
})

test('two posting requests for one version commit a single change visible on reopening', async ({ page }, info) => {
  const proof = await acceptanceProbe(page, info)
  const data = await seed(page)
  const draft = await data.send('/api/documents/example.inspection', completeInspectionPayload(data.equipment.id, 'Concurrent check'))
  const path = `/documents/example.inspection/${draft.id}`
  const state = () => page.request.get(`${data.origin}/api${path}/editor-state`, { headers: data.headers })
  const version = (await (await state()).json()).documentVersion
  const post = () => page.request.post(`${data.origin}/api${path}/actions/post`, {
    headers: { ...data.headers, 'Idempotency-Key': randomUUID() }, data: { expectedVersion: version },
  })
  await proof.outcome('competing-requests', checks => checks.concurrent([post, post], [200, 409]))
  const palette = await search(page, draft.number)
  await palette.getByText(draft.number, { exact: true }).click()
  await proof.outcome('committed-effects', async checks => {
    await checks.record(path, draft.id)
    expect((await (await state()).json()).documentVersion).toBe(version + 1)
  })
  await page.reload()
  await proof.outcome('reopened-state', checks => checks.text(page.getByText('Posted', { exact: true }).first(), 'Posted'))
  await proof.finish('inspection-concurrent-post', 'ngb-admin')
})

test('replaying a posting preserves its execution and rejects a changed request', async ({ page }, info) => {
  const proof = await acceptanceProbe(page, info)
  const data = await seed(page)
  const draft = await data.send('/api/documents/example.inspection', completeInspectionPayload(data.equipment.id, 'Repeatable check'))
  const path = `/api/documents/example.inspection/${draft.id}`
  const editor = () => page.request.get(`${data.origin}${path}/editor-state`, { headers: data.headers })
  const version = (await (await editor()).json()).documentVersion
  const post = (key: string, expectedVersion: number) => page.request.post(`${data.origin}${path}/actions/post`, {
    headers: { ...data.headers, 'Idempotency-Key': key }, data: { expectedVersion },
  })
  await proof.outcome('same-request', checks => checks.replay(
    key => post(key, version), (result: { executionId: string }) => result.executionId,
  ))
  await proof.outcome('conflicting-request', checks => checks.conflictingReplay(
    key => post(key, version + 1), 'document_action.idempotency_conflict',
  ))
  const dialog = await search(page, draft.number)
  await dialog.getByText(draft.number, { exact: true }).click()
  await proof.outcome('committed-effects', async checks => {
    await checks.record(`/documents/example.inspection/${draft.id}`, draft.id)
    await checks.text(page.getByText('Posted', { exact: true }).first(), 'Posted')
    expect((await (await editor()).json()).documentVersion).toBe(version + 1)
  })
  await proof.finish('inspection-post-replay', 'ngb-admin')
})

test('global search finds an existing number and catalog name and opens the exact records', async ({ page }, info) => {
  const proof = await acceptanceProbe(page, info)
  const data = await seed(page)
  let palette = await search(page, data.document.number)
  await expect(palette.getByText(data.document.number, { exact: true })).toBeVisible()
  await page.keyboard.press('Enter')
  await proof.outcome('number-or-code', checks => checks.url(`${data.origin}/documents/example.inspection/${data.document.id}`))
  // The previous input can still hold focus during the exit transition and consume the next shortcut.
  await expect(palette).toHaveCount(0)
  palette = await search(page, data.name)
  await expect(palette.getByText(data.name, { exact: true })).toBeVisible()
  await page.keyboard.press('Enter')
  await proof.outcome('opened-target', checks => checks.record(`/catalogs/example.equipment/${data.equipment.id}`, data.equipment.id))
  await proof.outcome('name', checks => checks.value(page.locator('[data-validation-key="display"] input'), data.name))
  await page.goto(`${data.origin}/catalogs/example.equipment`)
  palette = await search(page, data.code)
  await expect(palette.getByText(data.name, { exact: true })).toBeVisible()
  await page.keyboard.press('Enter')
  await proof.outcome('catalog-code', async checks => {
    await checks.url(`${data.origin}/catalogs/example.equipment/${data.equipment.id}`)
    await checks.value(page.locator('[data-validation-key="equipment_code"] input'), data.code)
  })
  const editor = page.locator('[data-ngb-entity-form]')
  await proof.outcome('named-fields', checks => checks.accessibleFields(editor, [
    { label: 'Equipment name', control: editor.getByRole('textbox', { name: 'Equipment name', exact: true }) },
    { label: 'Equipment code', control: editor.getByRole('textbox', { name: 'Equipment code', exact: true }) },
  ]))
  await proof.finish('record-search', 'ngb-admin')
})

test('first sign-in identifies a newly provisioned user without a profile prompt', async ({ page, browser }) => {
  const { origin, headers } = await signIn(page)
  const email = `reviewer-${randomUUID()}@example.test`
  const created = await page.request.post(`${origin}/api/security/users`, {
    headers,
    data: {
      email,
      firstName: 'Casey',
      lastName: 'Morgan',
      displayName: 'Inspection reviewer',
      enabled: true,
      temporaryPassword: process.env.NGB_EXAMPLE_PASSWORD!,
      requirePasswordUpdate: false,
      roleIds: [],
    },
  })
  expect(created.ok()).toBe(true)
  const user = await created.json()
  expect(user.userId).toBeTruthy()
  expect(user.authSubject).toBeTruthy()

  const context = await browser.newContext()
  try {
    const reviewer = await context.newPage()
    const [response] = await Promise.all([
      reviewer.waitForResponse(value => value.url() === `${origin}/api/security/me/access`),
      signIn(reviewer, email),
    ])
    expect(response.status()).toBe(200)
    expect(await response.json()).toMatchObject({
      userId: user.userId,
      authSubject: user.authSubject,
      isAuthenticated: true,
      isActive: true,
      isBootstrapAdmin: false,
      roles: [],
      permissions: [],
    })
  } finally {
    await context.close()
  }
})

test('global search does not disclose documents to a catalog-only reader', async ({ page, browser }, info) => {
  const data = await seed(page)
  const context = await browser.newContext()
  try {
    const reader = await context.newPage()
    const proof = await acceptanceProbe(reader, info)
    await signIn(reader, 'imitator')
    const searched = reader.waitForResponse(value => value.url().includes('/api/equipment-search?'))
    const palette = await search(reader, data.document.number)
    const response = await searched
    expect(response.status()).toBe(200)
    expect((await response.json()).items).toEqual([])
    await expect(palette.getByText(data.document.number, { exact: true })).toHaveCount(0)
    await proof.outcome('denied-result', checks => checks.text(palette.getByText(`No results for “${data.document.number}”`, { exact: true }),
      `No results for “${data.document.number}”`))
    await palette.getByRole('combobox').fill(data.name)
    await proof.outcome('permitted-result', checks => checks.text(palette.getByText(data.name, { exact: true }), data.name))
    await proof.finish('record-search-denial', 'example.content-reader')
  } finally {
    await context.close()
  }
})

test('the report header and composer show the same short business description', async ({ page }, info) => {
  const proof = await acceptanceProbe(page, info)
  await signIn(page)
  await page.getByRole('button', { name: 'Inspection summary', exact: true }).click()
  const description = 'Posted inspections by result within the inclusive UTC date range.'
  await proof.outcome('short-description', async checks => {
    await checks.text(page.getByTestId('report-page').getByText(description, { exact: true }), description)
    await page.getByRole('button', { name: 'Composer', exact: true }).click()
    await checks.text(page.getByTestId('report-composer-panel').getByText(description, { exact: true }), description)
  })
  await proof.finish('inspection-report-description', 'ngb-admin')
})

test('replacing a populated source clears its preview immediately and loads the new result', async ({ page }, info) => {
  const proof = await acceptanceProbe(page, info)
  const data = await seed(page)
  const replacement = await data.inspect('Follow-up required')
  await page.goto(`${data.origin}/inspection-sources/${data.equipment.id}`)
  const options = page.getByRole('button', { name: 'Show options', exact: true })
  const result = page.getByRole('status')
  const equipment = page.getByTestId('source-equipment')
  await options.click()
  await page.getByRole('option', { name: data.document.number, exact: true }).click()
  await expect(result).toHaveText('Safety check passed')
  await expect(equipment).toHaveText(`Equipment: ${data.name}`)

  let release!: () => void
  const held = new Promise<void>(resolve => { release = resolve })
  await page.route(`**/api/inspection-sources/${replacement.id}?*`, async route => {
    const response = await route.fetch()
    await held
    await route.fulfill({ response })
  })
  try {
    await options.click()
    await page.getByRole('option', { name: replacement.number, exact: true }).click()
    await proof.outcome('pending-replacement', async checks => {
      await checks.text(result, 'Select an available inspection to preview its result.')
      await checks.text(equipment, 'Equipment: —')
    })
  } finally {
    release()
  }
  await proof.outcome('replacement-header', async checks => {
    await checks.value(page.getByRole('combobox'), replacement.number)
    await checks.text(result, 'Follow-up required')
    await checks.text(equipment, `Equipment: ${data.name}`)
  })
  await page.getByRole('button', { name: 'Clear', exact: true }).click()
  await proof.outcome('cleared-header', async checks => {
    await checks.value(page.getByRole('combobox'), '')
    await checks.text(result, 'Select an available inspection to preview its result.')
    await checks.text(equipment, 'Equipment: —')
  })
  await proof.finish('dependency-replacement', 'ngb-admin')
})

for (const stage of ['source', 'dependent', 'failure'] as const) {
  test(`clearing during the ${stage} response keeps all dependent fields empty`, async ({ page }, info) => {
    const proof = await acceptanceProbe(page, info)
    const data = await seed(page)
    await page.goto(`${data.origin}/inspection-sources/${data.equipment.id}`)
    let release!: () => void
    let arrived!: () => void
    let delivered!: () => void
    const held = new Promise<void>(resolve => { release = resolve })
    const received = new Promise<void>(resolve => { arrived = resolve })
    const completed = new Promise<void>(resolve => { delivered = resolve })
    const pattern = stage === 'source'
      ? `**/api/inspection-sources/${data.document.id}?*`
      : `**/api/catalogs/example.equipment/${data.equipment.id}`
    await page.route(pattern, async route => {
      const response = await route.fetch()
      arrived()
      await held
      try {
        if (stage === 'failure') {
          await route.fulfill({ status: 503, json: { title: 'Dependent service unavailable' } })
        } else {
          await route.fulfill({ response })
        }
      } catch {
        // The cleared request may already be aborted.
      } finally {
        delivered()
      }
    })
    await page.getByRole('button', { name: 'Show options', exact: true }).click()
    await page.getByRole('option', { name: data.document.number, exact: true }).click()
    await received
    await page.getByRole('button', { name: 'Clear', exact: true }).click()
    release()
    await completed
    await proof.outcome(`late-${stage}`, async checks => {
      await checks.value(page.getByRole('combobox'), '')
      await checks.text(page.getByTestId('source-equipment'), 'Equipment: —')
      await checks.text(page.getByRole('status'), 'Select an available inspection to preview its result.')
    })
    await page.unroute(pattern)
    // A subsequent selection must recover normally after cancellation.
    await page.getByRole('button', { name: 'Show options', exact: true }).click()
    await page.getByRole('option', { name: data.document.number, exact: true }).click()
    await proof.text(page.getByTestId('source-equipment'), `Equipment: ${data.name}`)
    await proof.text(page.getByRole('status'), 'Safety check passed')
    await page.getByRole('button', { name: 'Clear', exact: true }).click()
    await proof.text(page.getByTestId('source-equipment'), 'Equipment: —')
    await proof.finish(`dependency-${stage}`, 'ngb-admin')
  })
}

test('journal readers can list entries and cannot create through the list, direct editor or server', async ({ page }, info) => {
  const proof = await acceptanceProbe(page, info)
  const { origin, headers } = await signIn(page, 'imitator')
  const path = '/accounting/general-journal-entries'
  const read = page.waitForResponse(response => new URL(response.url()).pathname === '/api' + path)
  await page.goto(origin + path)
  expect((await read).status()).toBe(200)
  const reloaded = page.waitForResponse(response => new URL(response.url()).pathname === '/api' + path)
  await page.getByRole('button', { name: 'Refresh', exact: true }).click()
  expect((await reloaded).status()).toBe(200)
  const create = page.getByTestId('journal-entry-list-page').getByRole('button', { name: 'Create' })
  await expect(create).toBeDisabled()
  const denied = await page.request.post(origin + '/api' + path, {
    headers, data: { dateUtc: '2026-06-08T12:00:00Z' },
  })
  await proof.outcome('journal-create-access', checks => checks.journalCreateAccess(false, create, denied))
  await proof.finish('journal-reader', 'example.content-reader')
})

test('dashboard shows actionable results on desktop and mobile and opens the matching report', async ({ page }, info) => {
  const proof = await acceptanceProbe(page, info)
  const { origin, inspect } = await seed(page)
  await inspect('Follow-up')
  await inspect('Rejected')
  const loaded = page.waitForResponse(response => new URL(response.url()).pathname === '/api/inspection-dashboard')
  const home = page.getByRole('button', { name: 'Dashboard', exact: true })
  await proof.outcome('dashboard-home', checks => checks.dashboardHome(home, '/dashboard'))
  const response = await loaded
  expect(response.ok(), await response.text()).toBe(true)
  const snapshot = await response.json()
  const formatted = new Intl.DateTimeFormat('en-US', { year: 'numeric', month: 'numeric', day: 'numeric', timeZone: 'UTC' })
    .format(new Date(snapshot.asOf + 'T00:00:00Z'))
  await proof.outcome('dashboard-context', checks => checks.dashboardContext(page.locator('main time'),
    '· Through ' + formatted))
  const attention = page.getByRole('region', { name: 'Requires attention' })
  const metrics = page.getByRole('region', { name: 'Monthly activity' })
  const toolbar = page.locator('.ngb-dashboard-toolbar-control')
  for (const [size, width] of [['desktop', 1280], ['mobile', 390]] as const) {
    await page.setViewportSize({ width, height: 844 })
    await proof.outcome('dashboard-layout:' + size, checks => checks.dashboardLayout(size, toolbar, attention, metrics))
  }
  expect(snapshot.followUp).toBeGreaterThan(0)
  expect(snapshot.rejected).toBeGreaterThan(0)
  const cards = [
    { section: attention, name: /flagged for follow-up/i, result: 'Follow-up', count: snapshot.followUp },
    { section: attention, name: /rejected inspections/i, result: 'Rejected', count: snapshot.rejected },
    { section: metrics, name: /marked as passed/i, result: 'Passed', count: snapshot.passed },
    { section: metrics, name: /completed inspections/i, result: null, count: snapshot.total },
  ]
  await proof.outcome('metric-scope', async checks => {
    for (const [index, item] of cards.entries()) {
      if (index) await page.goBack()
      const card = item.section.getByRole('button', { name: item.name })
      await expect(card.locator('strong')).toHaveText(String(item.count))
      const filters = item.result ? { result: { value: item.result, includeDescendants: false } } : null
      await checks.metricReport(card, 'example.inspection-summary', snapshot.parameters, filters)
    }
  })
  await expect(page).toHaveURL(new RegExp(origin + '/reports/'))
  await proof.finish('inspection-dashboard', 'ngb-admin')
})

test('dashboard defaults use the server reporting day across client time zones', async ({ page, browser }, info) => {
  const proof = await acceptanceProbe(page, info)
  const { origin } = await signIn(page)
  const other = await browser.newContext({ timezoneId: 'Pacific/Kiritimati' })
  try {
    const east = await other.newPage()
    await signIn(east)
    const instant = new Date().toISOString().slice(0, 10) + 'T16:00:00Z'
    for (const client of [page, east]) await client.clock.setFixedTime(new Date(instant))
    const loaded = page.waitForResponse(response => new URL(response.url()).pathname === '/api/inspection-dashboard')
    await Promise.all([page.goto(origin + '/dashboard'), east.goto(origin + '/dashboard')])
    await page.getByRole('button', { name: 'Refresh', exact: true }).click()
    const response = await loaded
    expect(response.ok()).toBe(true)
    const expected = new Date(response.headers().date).toISOString().slice(0, 10)
    await proof.outcome('business-calendar', checks => checks.businessCalendar([page.locator('main time'), east.locator('main time')], expected))
    await proof.finish('inspection-dashboard-calendar', 'ngb-admin')
  } finally {
    await other.close()
  }
})

test('a direct dashboard URL does not disclose figures to a restricted reader', async ({ page }) => {
  const { origin } = await signIn(page, 'reader')
  await expect(page.getByRole('button', { name: 'Dashboard', exact: true })).toHaveCount(0)
  const loaded = page.waitForResponse(response => new URL(response.url()).pathname === '/api/inspection-dashboard')
  await page.goto(origin + '/dashboard')
  expect((await loaded).status()).toBe(403)
  await expect(page.getByText('You do not have permission to view inspection results.')).toBeVisible()
  await expect(page.getByRole('region', { name: 'Monthly activity' })).toHaveCount(0)
})
