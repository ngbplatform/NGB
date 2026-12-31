import { page } from 'vitest/browser'
import { beforeEach, expect, test, vi } from 'vitest'
import { render } from 'vitest-browser-vue'
import { createMemoryHistory, createRouter } from 'vue-router'
import { defineComponent, nextTick, watch, type Component } from 'vue'
import { useAccessStore } from '../../../../src/ngb/security/useAccessStore'
import { createPinia } from 'pinia'
import { useFeatureStore } from '../../../../src/ngb/features/useFeatureStore'
import NgbCommunicationsPage from '../../../../src/ngb/communications/NgbCommunicationsPage.vue'
import { capabilities } from '../../../../src/ngb/communications/api'
import { download } from '../../../../src/ngb/communications/download'
import { historyPath } from '../../../../src/ngb/communications/navigation'
import { useCommunicationHistory } from '../../../../src/ngb/communications/useCommunicationHistory'

const http = vi.hoisted(() => ({
  get: vi.fn(),
  post: vi.fn(),
  file: vi.fn(),
  enabled: true,
  admin: true,
  canView: false,
  viewAll: true,
}))

vi.mock('../../../../src/ngb/api/http', () => ({
  httpGet: http.get,
  httpPost: http.post,
  httpPostFile: http.file,
  httpDelete: vi.fn(),
  httpPut: vi.fn(),
}))

vi.mock('../../../../src/ngb/features/api', () => ({
  getFeatures: async () => [{ code: 'Communications', enabled: http.enabled }],
}))

vi.mock('../../../../src/ngb/security/api', () => ({
  getCurrentAccess: async () => ({
    isActive: true,
    isBootstrapAdmin: http.admin,
    authSubject: 'fixture',
    accessVersion: http.viewAll ? 1 : 2,
    permissions: http.canView ? [
      { resourceKind: 'system', resourceCode: 'communications', actionCode: 'view' },
      ...(http.viewAll ? [
        { resourceKind: 'system', resourceCode: 'communications', actionCode: 'view_all' },
        { resourceKind: 'system', resourceCode: 'communications', actionCode: 'resend' },
      ] : []),
    ] : [],
    roles: [],
  }),
}))

const row = {
  id: 'delivery',
  status: 'Unknown',
  target: null,
  createdAtUtc: '2026-12-12T12:00:00Z',
  source: 'WorkCenter',
  recipient: 'Recipient',
  address: 'before@example.test',
  channel: 'Email',
  subject: 'Monthly statement',
  sender: 'sender@example.test',
  provider: 'smtp',
  attachments: 1,
  attempts: 1,
}
const target = { kind: 'Document' as const, id: '42', typeCode: 'sample.quote' }
const options = {
  channels: [{ value: 'Email', label: 'Email' }, { value: 'Sms', label: 'SMS' }],
  statuses: [
    { value: 'Accepted', label: 'Accepted' },
    { value: 'RetryScheduled', label: 'Retry Scheduled' },
  ],
  sources: [
    { value: 'BusinessObject', label: 'Business Record' },
    { value: 'WorkCenter', label: 'Work Center' },
    { value: 'PlatformJob', label: 'Background Job' },
  ],
  recordTypes: [
    { value: 'sample.quote', label: 'Quote' },
    { value: 'other.document', label: 'Sales Order' },
  ],
}
const button = (name: string) => page.getByRole('button', { name, exact: true })

async function select(name: string, label: string) {
  await button(name).click()
  await page.getByRole('option', { name: label, exact: true }).click()
}

async function openHistory(path = '/communications', component: Component = NgbCommunicationsPage) {
  const pinia = createPinia()
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [{ path: '/communications', component: NgbCommunicationsPage }],
  })
  await router.push(path)
  const view = await render(component, { global: { plugins: [pinia, router] } })
  return { features: useFeatureStore(pinia), access: useAccessStore(pinia), router, view }
}

async function mountHistory() {
  let history!: ReturnType<typeof useCommunicationHistory>
  http.post.mockResolvedValueOnce({ items: [row], nextCursor: null })
  const { features } = await openHistory('/communications', defineComponent({
    setup() {
      history = useCommunicationHistory()
      return () => null
    },
  }))
  await vi.waitFor(() => expect(history.page.value.items).toHaveLength(1))
  return { history, features }
}

beforeEach(() => {
  http.enabled = true
  http.admin = true
  http.canView = false
  http.viewAll = true
  http.get.mockReset()
  http.post.mockReset()
  http.file.mockReset()
})

test('direct navigation fails closed and toggling the feature removes existing data', async () => {
  http.enabled = false
  const { features: store } = await openHistory()
  await expect.element(page.getByRole('alert')).toBeVisible()
  expect(http.post).not.toHaveBeenCalled()

  http.post.mockResolvedValue({ items: [row], nextCursor: null })
  http.enabled = true
  await store.load(true)
  await expect.element(page.getByText(row.subject)).toBeInTheDocument()
  store.reset()
  await expect.element(page.getByText(row.subject)).not.toBeInTheDocument()
  expect(http.post).toHaveBeenCalledTimes(1)
})

test('shows server labels in the table, drawer and filters while submitting codes', async () => {
  const quote = { ...row, source: 'BusinessObject', target, status: 'RetryScheduled' }
  const job = { ...row, id: 'job', source: 'PlatformJob', status: 'Accepted', channel: 'Sms', subject: 'Reminder' }
  http.post.mockResolvedValue({ items: [quote, job], nextCursor: null, options })
  http.get.mockResolvedValue({ item: quote, text: 'Follow up', files: [] })
  await openHistory()
  const table = page.getByRole('table', { name: 'Deliveries' })
  await expect.element(table).toBeVisible()
  await expect.element(table.getByText('Quote')).toBeVisible()
  await expect.element(table.getByText('Background Job')).toBeVisible()
  await expect.element(table.getByText('SMS')).toBeVisible()
  await expect.element(table.getByText('Retry Scheduled')).toBeVisible()
  await expect.element(table).not.toHaveTextContent(/sample\.quote|BusinessObject|PlatformJob|RetryScheduled/)
  await expect.element(page.getByRole('columnheader', { name: /^(Source|Object)$/ })).not.toBeInTheDocument()
  await expect.element(button('Next')).not.toBeInTheDocument()

  await table.getByText(quote.subject).click()
  await expect.element(page.getByText('Follow up')).toBeVisible()
  await expect.element(page.getByRole('dialog')).toHaveTextContent('Retry Scheduled')
  await button('Close').click()
  await select('Status', 'Retry Scheduled')
  await select('Sent from', 'Background Job')
  await button('Oldest first').click()
  await vi.waitFor(() => expect(http.post.mock.calls[1]?.[1]).toMatchObject({
    status: 'RetryScheduled', source: 'PlatformJob', ascending: true, cursor: null,
  }))
})

test('uses safe labels and a single details request for failed deliveries with missing metadata', async () => {
  const failed = {
    ...row, status: 'Failed', attempts: 2, recipient: null, address: null, provider: '',
    channel: 'retired.channel', source: 'retired.source',
  }
  const addressed = { ...row, id: 'addressed', status: 'Accepted', recipient: null, subject: '' }
  const statuses = [...options.statuses, { value: 'Failed', label: 'Failed' }]
  http.post.mockResolvedValueOnce({ items: [failed, addressed], nextCursor: null, options: { ...options, statuses } })
    .mockResolvedValueOnce({ confirmation: 'linked', recipients: [{ name: null, address: null }] })
  http.get.mockResolvedValueOnce({ item: failed, files: [], text: 'Failed message', reason: 'Rejected', canResend: true })
  await openHistory()

  const table = page.getByRole('table', { name: 'Deliveries' })
  await expect.element(table.getByText('Failed')).toHaveClass('text-ngb-danger')
  await expect.element(table).not.toHaveTextContent(/retired\./)
  await expect.element(button('View delivery for ' + row.address)).toBeVisible()
  const failedRow = table.getByRole('row', { name: /Failed/ })
  const addressedRow = table.getByRole('row', { name: row.address })
  expect(failedRow.getByRole('cell', { name: '—' }).elements()).toHaveLength(3)
  expect(addressedRow.getByRole('cell', { name: '—' }).elements()).toHaveLength(1)
  await button('View delivery for ' + failed.subject).click()
  const drawer = page.getByRole('dialog')
  await expect.element(drawer).toHaveTextContent('2 attempts')
  await expect.element(drawer).not.toHaveTextContent(/Provider:|To /)
  expect(http.get).toHaveBeenCalledOnce()
  await page.getByText('Delivery diagnostics').click()
  await expect.element(page.getByText('Reason: Rejected')).toBeVisible()
  await button('Resend').click()
  await expect.element(page.getByText(/Send the original message and files to the linked recipient/)).toBeVisible()
})

test('uses the address alone in details and a linked name for a resend without an address', async () => {
  const item = { ...row, recipient: null, provider: '' }
  http.post.mockResolvedValueOnce({ items: [item], nextCursor: null })
    .mockResolvedValueOnce({ confirmation: 'named', recipients: [{ name: 'Reviewer', address: null }] })
  http.get.mockResolvedValueOnce({ item, files: [], text: 'Example', canResend: true })
  await openHistory()
  await button('View delivery for ' + row.address).click()
  await expect.element(page.getByRole('dialog')).toHaveTextContent('To ' + row.address)
  await expect.element(page.getByText('Delivery diagnostics')).not.toBeInTheDocument()
  await button('Resend').click()
  await expect.element(page.getByText(/Send the original message and files to Reviewer/)).toBeVisible()
})

test('keeps the selected channel on empty legacy pages and navigates back without reapplying the same order', async () => {
  http.post.mockResolvedValueOnce({ items: [row], nextCursor: null })
    .mockResolvedValue({ items: [], nextCursor: null })
  const { router } = await openHistory()
  await expect.element(page.getByText(row.subject)).toBeVisible()
  await button('Newest first').click()
  expect(http.post).toHaveBeenCalledOnce()
  await select('Channel', row.channel)
  await button('Apply').click()
  await expect.element(page.getByText('No communications match these filters.')).toBeVisible()
  await expect.element(button('Channel')).toHaveTextContent(row.channel)
  expect(http.post.mock.calls[1]?.[1].channel).toBe(row.channel)

  await router.push(historyPath(target))
  await expect.element(button('Clear record filter')).toBeVisible()
  await button('Back').click()
  await vi.waitFor(() => expect(router.currentRoute.value.fullPath).toBe('/communications'))
  await expect.element(button('Clear record filter')).not.toBeInTheDocument()
})

test('leaving while a filter request is pending cancels navigation and ignores its result', async () => {
  const pending = Promise.withResolvers<unknown>()
  http.post.mockResolvedValueOnce({ items: [row], nextCursor: null }).mockReturnValueOnce(pending.promise)
  const { view } = await openHistory()
  await expect.element(page.getByText(row.subject)).toBeVisible()
  await button('Apply').click()
  const signal = http.post.mock.calls[1]?.[2].signal
  await view.unmount()
  expect(signal.aborted).toBe(true)
  pending.resolve({ items: [row], nextCursor: null })
  await nextTick()
  await expect.element(page.getByRole('table')).not.toBeInTheDocument()
})

test('keeps the record name visible on an empty page and hides unknown type codes', async () => {
  http.post.mockResolvedValueOnce({ items: [], nextCursor: null, options, targetDisplay: 'Q-42' })
    .mockResolvedValueOnce({ items: [], nextCursor: null, options })
  const { router } = await openHistory(historyPath(target))
  await expect.element(page.getByText('Quote', { exact: true })).toBeVisible()
  await expect.element(page.getByText('Q-42')).toBeVisible()
  await expect.element(page.getByText(/sample\.quote/)).not.toBeInTheDocument()
  await router.replace(historyPath({ ...target, typeCode: 'private.unknown' }))
  await expect.element(page.getByText('Selected record')).toBeVisible()
  await expect.element(page.getByText('Q-42')).not.toBeInTheDocument()
  await expect.element(page.getByText(/private\.unknown/)).not.toBeInTheDocument()
})

test('uses the object scope, resets the cursor and discards stale pages', async () => {
  const signal = new AbortController().signal
  await capabilities(target, signal)
  expect(http.get).toHaveBeenCalledWith('/api/communications/capabilities', {
    kind: target.kind, typeCode: target.typeCode, objectId: target.id,
  }, { signal })

  http.post.mockResolvedValueOnce({ items: [{ ...row, target }], nextCursor: 'second' })
    .mockResolvedValueOnce({ items: [], nextCursor: null })
    .mockResolvedValueOnce({ items: [row], nextCursor: 'second' })
    .mockRejectedValueOnce(new Error('Temporary error'))
    .mockResolvedValueOnce({ items: [], nextCursor: null })
  await openHistory(historyPath(target))
  await expect.element(button('Next')).toBeEnabled()
  expect(http.post.mock.calls[0]?.[1]).toMatchObject({ target, cursor: null })
  await button('Next').click()
  await expect.element(page.getByText('Page 2')).toBeInTheDocument()
  expect(http.post.mock.calls[1]?.[1]).toMatchObject({ target, cursor: 'second' })
  await button('Previous').click()
  await expect.element(page.getByText('Page 1')).toBeInTheDocument()
  await page.getByRole('textbox', { name: 'Recipient or subject' }).fill(' missing ')
  await button('Apply').click()
  await expect.element(page.getByRole('alert')).toHaveTextContent('Temporary error')
  expect(http.post.mock.calls[3]?.[1]).toMatchObject({ search: 'missing', cursor: null })
  await button('Clear record filter').click()
  await expect.element(page.getByText('No communications match these filters.')).toBeVisible()
  expect(http.post.mock.calls[4]?.[1]).toMatchObject({ target: null, cursor: null })
})

test('warns about an unknown outcome and a changed address before requesting a new delivery', async () => {
  http.post.mockResolvedValueOnce({ items: [row], nextCursor: null })
    .mockResolvedValueOnce({
      recipients: [{ address: 'after@example.test' }],
      previousAddress: row.address,
      confirmation: 'confirmed',
    })
    .mockRejectedValueOnce(new Error('Connection lost'))
    .mockResolvedValueOnce({ operationId: 'copy' })
  http.get.mockResolvedValueOnce({
    item: row,
    text: 'Plain text message',
    files: [{ id: 'snapshot', name: 'Quote.xlsx', size: 15, generated: true }],
    canResend: true,
    reason: 'handoff_unknown',
    completedAtUtc: row.createdAtUtc,
  })
  http.file.mockResolvedValue({ blob: new Blob(['test']) })
  const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {})
  try {
    await openHistory()
    await page.getByText(row.subject).click()
    await expect.element(page.getByText('Plain text message')).toBeVisible()
    await expect.element(page.getByText(/may create a duplicate/)).toBeVisible()
    await button('Quote.xlsx · 15 bytes').click()
    await vi.waitFor(() => expect(click).toHaveBeenCalledOnce())
    await button('Resend').click()
    await expect.element(page.getByText('The recipient address has changed.')).toBeVisible()
    await button('Confirm resend').click()
    await expect.element(page.getByRole('alert')).toHaveTextContent('Connection lost')
    await button('Confirm resend').click()
    await expect.element(page.getByText('A new copy was queued.')).toBeVisible()
    expect(http.post.mock.calls[2]?.[1]).toEqual(http.post.mock.calls[3]?.[1])
    expect(http.post.mock.calls[3]?.[0]).toBe('/api/communications/deliveries/delivery/resend')
  } finally {
    click.mockRestore()
  }
})

test('applies the complete local calendar range and restores the list after a read error', async ({ onTestFinished }) => {
  vi.useFakeTimers({ toFake: ['Date'] })
  onTestFinished(() => {
    vi.useRealTimers()
  })
  vi.setSystemTime(new Date(2026, 2, 15, 12))

  http.post.mockRejectedValueOnce(new Error('Temporarily offline'))
    .mockResolvedValueOnce({ items: [row], nextCursor: null, options })
    .mockResolvedValueOnce({ items: [], nextCursor: null, options })
  await openHistory()
  await expect.element(page.getByRole('alert')).toHaveTextContent('Temporarily offline')
  await button('Refresh').click()
  await expect.element(page.getByText(row.subject)).toBeVisible()
  await page.getByText('More filters').click()
  await select('Channel', 'Email')
  await select('Status', 'Accepted')
  await select('Sent from', 'Business Record')
  await select('Record type', 'Quote')
  await select('Attachments', 'With files')
  await button('From').click()
  await button('1').click()
  await button('Through').click()
  await button('31').click()
  await expect.element(button('From')).toHaveTextContent('03/01/2026')
  await expect.element(button('Through')).toHaveTextContent('03/31/2026')
  expect(http.post).toHaveBeenCalledTimes(2)
  for (const [name, value] of [['Provider', 'smtp'], ['Template', 'quote'], ['Sender', 'sender']]) {
    await page.getByRole('textbox', { name, exact: true }).fill(' ' + value + ' ')
  }
  await button('Apply').click()
  await vi.waitFor(() => expect(http.post).toHaveBeenCalledTimes(3))
  expect(http.post.mock.calls[2]?.[1]).toMatchObject({
    channel: 'Email',
    status: 'Accepted',
    source: 'BusinessObject',
    ascending: false,
    hasFiles: true,
    fromUtc: new Date(2026, 2, 1).toISOString(),
    untilUtc: new Date(2026, 3, 1).toISOString(),
    provider: 'smtp',
    template: 'quote',
    sender: 'sender',
    typeCode: 'sample.quote',
    cursor: null,
  })
  await expect.element(page.getByText(row.subject)).not.toBeInTheDocument()
})

test('clears both date filters without submitting the history form until Apply', async () => {
  http.post.mockResolvedValue({ items: [row], nextCursor: null, options })
  await openHistory()
  await expect.element(page.getByText(row.subject)).toBeVisible()
  await page.getByText('More filters').click()

  for (const field of ['From', 'Through']) {
    await button(field).click()
    await button('Today').click()
    await expect.element(button(field)).not.toHaveTextContent('mm/dd/yyyy')
    await button(field).click()
    await button('Clear').click()
    await expect.element(button(field)).toHaveTextContent('mm/dd/yyyy')
  }

  expect(http.post).toHaveBeenCalledTimes(1)
  await button('Apply').click()
  await vi.waitFor(() => expect(http.post).toHaveBeenCalledTimes(2))
  expect(http.post.mock.calls[1]?.[1]).toMatchObject({ fromUtc: null, untilUtc: null })
})

test('distinguishes acceptance from inbox delivery and checks access to the original message', async () => {
  http.post.mockResolvedValue({ items: [row], nextCursor: null })
  http.get.mockResolvedValueOnce({
    item: { ...row, status: 'Accepted', sender: null, address: null },
    text: 'Copied message',
    files: [],
    canResend: false,
    resendOf: 'original',
  }).mockRejectedValueOnce(new Error('Access revoked'))
  await openHistory()
  await page.getByText(row.subject).click()
  await expect.element(page.getByText(/Inbox delivery is unconfirmed/)).toBeVisible()
  await expect.element(button('Resend')).not.toBeInTheDocument()
  await button('Original communication').click()
  await expect.element(page.getByRole('alert')).toHaveTextContent('Access revoked')
  await expect.element(page.getByText('Copied message')).not.toBeInTheDocument()
  expect(http.get).toHaveBeenLastCalledWith('/api/communications/deliveries/original', {}, { signal: expect.any(AbortSignal) })
})

test('uses sealed originals before confirmation and revokes local download URLs for saved files', async () => {
  const signal = new AbortController().signal
  const file = { id: 'original', name: 'Invoice.pdf', size: 4, generated: false }
  const url = 'https://storage.example.test/invoice'
  http.post.mockResolvedValueOnce({ url })
  http.file.mockResolvedValue({ blob: new Blob(['file']) })
  const anchors: HTMLAnchorElement[] = []
  const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
    anchors.push(this)
  })
  const revoke = vi.spyOn(URL, 'revokeObjectURL')
  try {
    await download(file, false, signal)
    expect(http.post).toHaveBeenCalledWith('/api/attachments/original/download', undefined, { signal })
    expect(anchors[0]?.href).toBe(url)
    expect(anchors[0]?.rel).toContain('noreferrer')
    expect(http.file).not.toHaveBeenCalled()
    await download(file, true, signal)
    expect(http.file).toHaveBeenCalledWith('/api/communications/attachments/original/download', undefined, { signal })
    expect(anchors[1]?.download).toBe(file.name)
    expect(anchors[1]?.href).toMatch(/^blob:/)
    await download({ ...file, generated: true }, false, signal)
    expect(anchors[2]?.href).toMatch(/^blob:/)
    expect(http.post).toHaveBeenCalledOnce()
    expect(http.file).toHaveBeenCalledTimes(2)
    await vi.waitFor(() => expect(revoke).toHaveBeenCalledWith(anchors[1]?.href), { timeout: 3000 })
  } finally {
    click.mockRestore()
    revoke.mockRestore()
  }
})

test('an active non-administrator without the history permission cannot request a page', async () => {
  http.admin = false
  await openHistory()
  await expect.element(page.getByRole('alert')).toHaveTextContent('unavailable for this account')
  expect(http.post).not.toHaveBeenCalled()
})

test.each(['resolve', 'reject'])('discards a late page after access is revoked (%s)', async outcome => {
  const pending = Promise.withResolvers<unknown>()
  http.post.mockReturnValueOnce(pending.promise)
  const { features: store } = await openHistory()
  await vi.waitFor(() => expect(http.post).toHaveBeenCalledOnce())
  const signal = http.post.mock.calls[0]?.[2].signal
  store.reset()
  await expect.element(page.getByRole('alert')).toHaveTextContent('unavailable for this account')
  expect(signal.aborted).toBe(true)
  if (outcome === 'resolve') pending.resolve({ items: [row], nextCursor: null })
  else pending.reject(new Error('Old account'))
  await expect.element(page.getByRole('alert')).toHaveTextContent('unavailable for this account')
  await expect.element(page.getByText(row.subject)).not.toBeInTheDocument()
})

test.each(['details', 'details-error', 'preview', 'confirm', 'file'])('closing the drawer cancels pending %s', async phase => {
  const pending = Promise.withResolvers<unknown>()
  const file = { id: 'snapshot', name: 'Statement.xlsx', size: 42, generated: true }
  const details = { item: row, files: [file], text: 'Private statement', canResend: true }
  const preview = { previousAddress: row.address, recipients: [{ address: row.address }], confirmation: 'intent' }
  http.post.mockResolvedValueOnce({ items: [row], nextCursor: null })
  http.get.mockResolvedValueOnce(details)
  if (phase.startsWith('details')) http.get.mockReset().mockReturnValueOnce(pending.promise)
  if (phase === 'preview') http.post.mockReturnValueOnce(pending.promise)
  if (phase === 'confirm') http.post.mockResolvedValueOnce(preview).mockReturnValueOnce(pending.promise)
  if (phase === 'file') http.file.mockReturnValueOnce(pending.promise)
  await openHistory()
  await page.getByText(row.subject).click()
  await expect.element(page.getByTestId('drawer-panel')).toBeVisible()
  const signal = http.get.mock.calls[0]?.[2].signal
  if (phase === 'preview' || phase === 'confirm') await button('Resend').click()
  if (phase === 'confirm') {
    await expect.element(page.getByText('The recipient address has changed.')).not.toBeInTheDocument()
    await button('Confirm resend').click()
  }
  if (phase === 'file') {
    const attachment = button('Statement.xlsx · 42 bytes')
    await expect.element(attachment).toBeVisible()
    await attachment.click()
    await attachment.click()
    expect(http.file).toHaveBeenCalledOnce()
  }
  await button('Close').click()
  await vi.waitFor(() => expect(signal.aborted).toBe(true))
  if (phase === 'details-error' || phase === 'file') pending.reject(new Error('Obsolete error'))
  else if (phase === 'details') pending.resolve(details)
  else if (phase === 'preview') pending.resolve(preview)
  else pending.resolve({ deliveryIds: ['copied'] })
  await expect.element(page.getByTestId('drawer-panel')).not.toBeInTheDocument()
  await expect.element(page.getByRole('alert')).not.toBeInTheDocument()

  http.get.mockResolvedValueOnce({ ...details, text: 'Current message' })
  await page.getByText(row.subject).click()
  await expect.element(page.getByText('Current message')).toBeVisible()
  await expect.element(button('Resend')).toBeEnabled()
  await expect.element(page.getByText('A new copy was queued.')).not.toBeInTheDocument()
})

test('keeps only the selected delivery present in a concurrent refresh', async () => {
  const refresh = Promise.withResolvers<unknown>()
  http.post.mockResolvedValueOnce({ items: [row], nextCursor: null }).mockReturnValueOnce(refresh.promise)
  http.get.mockResolvedValueOnce({ item: row, text: 'Previous message', files: [] })
  await openHistory()
  await expect.element(page.getByText(row.subject)).toBeVisible()
  await button('Refresh').click()
  await page.getByText(row.subject).click()
  await expect.element(page.getByText('Previous message')).toBeVisible()
  refresh.resolve({ items: [{ ...row, id: 'new', subject: 'Current' }], nextCursor: null })

  await expect.element(page.getByText('Previous message')).not.toBeInTheDocument()
  await expect.element(page.getByText('Current')).toBeVisible()
  expect(http.get.mock.calls[0]?.[2].signal.aborted).toBe(true)
})

test('a submit during feature revocation cannot start another history request', async () => {
  http.post.mockResolvedValueOnce({ items: [row], nextCursor: null })
  const { features: store } = await openHistory()
  await expect.element(page.getByText(row.subject)).toBeVisible()
  const form = (button('Apply').element() as HTMLButtonElement).form!
  store.reset()
  form.requestSubmit()

  await expect.element(page.getByRole('alert')).toHaveTextContent('unavailable for this account')
  expect(http.post).toHaveBeenCalledOnce()
})

test('purges cached details when a regular user loses only elevated rights', async () => {
  http.post.mockResolvedValueOnce({ items: [row], nextCursor: null }).mockResolvedValue({ items: [], nextCursor: null })
  http.get.mockResolvedValueOnce({ item: row, text: 'Synthetic body', files: [], canResend: true })
  http.admin = false
  http.canView = true
  const { access } = await openHistory()
  await page.getByText(row.subject).click()
  await expect.element(button('Resend')).toBeVisible()
  http.viewAll = false
  await access.load(true)
  await nextTick()
  expect(access.current?.accessVersion).toBe(2)
  expect(access.hasPermission('system.communications.view')).toBe(true)
  expect(access.hasPermission('system.communications.resend')).toBe(false)
  expect(http.post).toHaveBeenCalledTimes(2)
  await expect.element(page.getByText('Synthetic body')).not.toBeInTheDocument()
  await expect.element(button('Resend')).not.toBeInTheDocument()
})

test('refreshes the drawer when the same ID has a new status', async () => {
  const refresh = Promise.withResolvers<unknown>()
  const pending = { ...row, status: 'Processing' }
  const updated = { ...row, status: 'Accepted' }
  http.post.mockResolvedValueOnce({ items: [pending], nextCursor: null })
    .mockReturnValueOnce(refresh.promise)
  http.get.mockResolvedValueOnce({ item: pending, text: 'Synthetic body', files: [], canResend: false })
    .mockResolvedValueOnce({ item: updated, text: 'Synthetic body', files: [], canResend: true })
  await openHistory()
  await expect.element(page.getByText(row.subject)).toBeVisible()
  await button('Refresh').click()
  await page.getByText(row.subject).click()
  await expect.element(page.getByText('Synthetic body')).toBeVisible()
  refresh.resolve({ items: [updated], nextCursor: null })
  await vi.waitFor(() => expect(document.querySelector('section')?.textContent).toContain('Accepted'))
  await vi.waitFor(() => expect(http.post).toHaveBeenCalledTimes(2))
  await nextTick()
  expect(http.get).toHaveBeenCalledTimes(2)
  await expect.element(page.getByTestId('drawer-panel')).toHaveTextContent('Accepted')
})

test('keeps unchanged details and reloads them when only the attempt count changes', async () => {
  const { history } = await mountHistory()
  const retried = { ...row, attempts: 2 }
  http.get.mockResolvedValueOnce({ item: row, files: [], text: 'First attempt' })
    .mockResolvedValueOnce({ item: retried, files: [], text: 'Second attempt' })
  http.post.mockResolvedValueOnce({ items: [row], nextCursor: null })
    .mockResolvedValueOnce({ items: [retried], nextCursor: null })
  await history.view(row.id)
  await history.load()
  expect(http.get).toHaveBeenCalledOnce()
  expect(history.delivery.value?.text).toBe('First attempt')
  await history.load()
  await vi.waitFor(() => expect(history.delivery.value?.text).toBe('Second attempt'))
  expect(http.get).toHaveBeenCalledTimes(2)
})

test('defaults to the first row when the navigation stack is cleared', async () => {
  const { history } = await mountHistory()
  history.cursors.value.push({ cursor: 'next', offset: 10 })
  expect(history.offset.value).toBe(10)
  history.cursors.value = []
  expect(history.offset.value).toBe(0)
})

test('blocks stale detail actions on access loss', async () => {
  const { history, features } = await mountHistory()
  features.reset()
  await history.view(row.id)
  expect(http.get).not.toHaveBeenCalled()
  expect(history.selected.value).toBe('')
  expect(history.page.value.items).toEqual([])
})

test('requires permission and a fresh preview before a single confirmed resend', async () => {
  const { history } = await mountHistory()
  const details = { item: row, text: 'Example', files: [] }
  http.get.mockResolvedValueOnce({ ...details, canResend: false })
    .mockResolvedValueOnce({ ...details, canResend: true })
  http.post.mockResolvedValueOnce({ confirmation: 'previewed', recipients: [{ address: row.address }] })
    .mockResolvedValueOnce({ operationId: 'copy' })
  await history.view(row.id)
  await history.act('preview')
  await history.view(row.id)
  await history.act('confirm')
  // @ts-expect-error An unrecognized action from a JavaScript caller must not submit a resend.
  await history.act('resend')
  expect(http.post).toHaveBeenCalledOnce()

  await history.act('preview')
  await history.act('preview')
  expect(http.post).toHaveBeenCalledTimes(2)
  await history.act('confirm')
  await history.act('preview')
  expect(history.receipt.value?.operationId).toBe('copy')
  expect(http.post).toHaveBeenCalledTimes(3)
  expect(http.post.mock.calls[2]?.[1].confirmation).toBe('previewed')
})

test('closing details as the resend settles prevents a receipt from reappearing', async () => {
  const { history } = await mountHistory()
  http.get.mockResolvedValueOnce({ item: row, text: 'Example', files: [], canResend: true })
  http.post.mockResolvedValueOnce({ confirmation: 'intent', recipients: [{ address: row.address }] })
    .mockResolvedValueOnce({ operationId: 'copy' })
  await history.view(row.id)
  await history.act('preview')
  const stop = watch(history.uncertain, pending => {
    if (!pending) history.close()
  }, { flush: 'sync' })
  try {
    await history.act('confirm')
    expect(http.post.mock.calls[2]?.[2].signal.aborted).toBe(true)
    expect(history.selected.value).toBe('')
    expect(history.receipt.value).toBeNull()
    expect(history.detailError.value).toBe('')
  } finally {
    stop()
  }
})

test('aborts pre-revocation requests even when the page remains authorized', async () => {
  const pending = Promise.withResolvers<unknown>()
  http.post.mockReturnValueOnce(pending.promise).mockResolvedValue({ items: [], nextCursor: null })
  http.admin = false
  http.canView = true
  const { access } = await openHistory()
  await vi.waitFor(() => expect(http.post).toHaveBeenCalledOnce())
  expect(access.hasPermission('system.communications.view_all')).toBe(true)
  http.viewAll = false
  await access.load(true)
  await nextTick()
  expect(access.hasPermission('system.communications.view_all')).toBe(false)
  expect(http.post.mock.calls[0]?.[2].signal.aborted).toBe(true)
  pending.resolve({ items: [row], nextCursor: null })
  await nextTick()
  await expect.element(page.getByText(row.subject)).not.toBeInTheDocument()
})

test.each(['?id=42', '?typeCode=x&kind=Document&id=42&id=43', '?typeCode=x&kind=Unknown&id=42'])(
  'never requests global history for a malformed scope %s', async query => {
    await openHistory('/communications' + query)
    await expect.element(page.getByRole('alert')).toHaveTextContent('Invalid communications history object filter')
    expect(http.post).not.toHaveBeenCalled()
  },
)

test('suspends the global type filter only while an object is selected', async () => {
  http.post.mockResolvedValue({ items: [], nextCursor: null, options })
  const { router } = await openHistory()
  await page.getByText('More filters').click()
  await select('Record type', 'Sales Order')
  await router.replace(historyPath(target))
  await vi.waitFor(() => expect(http.post.mock.calls[1]?.[1]).toMatchObject({ target, typeCode: null }))
  await router.replace('/communications')
  await vi.waitFor(() => expect(http.post.mock.calls[2]?.[1]).toMatchObject({ target: null, typeCode: 'other.document' }))
})

test('retains an unresolved resend across closing and reopening the drawer', async () => {
  const item = { ...row, target, source: 'BusinessObject' }
  const preview = { confirmation: 'same', recipients: [{ address: item.address }] }
  http.get.mockResolvedValue({ item, files: [], text: 'Example', canResend: true })
  http.post.mockResolvedValueOnce({ items: [item], nextCursor: null })
    .mockResolvedValueOnce(preview)
    .mockRejectedValueOnce(new Error('Lost reply'))
    .mockResolvedValueOnce(preview)
    .mockResolvedValueOnce({ operationId: 'copy' })
  await openHistory()
  await page.getByText(item.subject).click()
  await button('Resend').click()
  await button('Confirm resend').click()
  await expect.element(page.getByText('Lost reply')).toBeVisible()
  await button('Close').click()
  await page.getByText(item.subject).click()
  await button('Resend').click()
  await expect.element(page.getByText(/Retry with the same request ID/)).toBeVisible()
  await button('Confirm resend').click()
  await expect.element(page.getByText('A new copy was queued.')).toBeVisible()
  expect(http.post.mock.calls[2]?.[1]).toEqual(http.post.mock.calls[4]?.[1])
})
