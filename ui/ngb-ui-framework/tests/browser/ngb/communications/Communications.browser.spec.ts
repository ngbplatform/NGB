import { page, userEvent } from 'vitest/browser'
import { beforeEach, expect, test, vi } from 'vitest'
import { render } from 'vitest-browser-vue'
import NgbCommunicationComposer from '../../../../src/ngb/communications/NgbCommunicationComposer.vue'
import type { CommunicationCapabilities } from '../../../../src/ngb/communications/types'

const gateway = vi.hoisted(() => ({
  post: vi.fn(),
  download: vi.fn(),
  attachments: vi.fn(),
  requestUpload: vi.fn(),
  upload: vi.fn(),
  complete: vi.fn(),
}))

vi.mock('../../../../src/ngb/api/http', () => ({
  httpPost: gateway.post,
  httpGet: vi.fn(),
  httpPostFile: vi.fn(),
}))
vi.mock('../../../../src/ngb/communications/download', () => ({ download: gateway.download }))

vi.mock('../../../../src/ngb/business-objects/api', () => ({
  contentApi: {
    attachments: gateway.attachments,
    requestUpload: gateway.requestUpload,
    complete: gateway.complete,
  },
  uploadBytes: gateway.upload,
}))

const target = { kind: 'Document' as const, typeCode: 'example.quote', id: 'quote' }
const capabilities: CommunicationCapabilities = {
  scenarios: [{
    channel: 'Email',
    addressInputType: 'email',
    subjectLabel: 'Subject',
    allowsAttachments: true,
    code: 'proposal',
    label: 'Proposal',
    requiresPeriod: false,
    generatedFile: true,
    customRecipient: true,
  }],
  canAttach: true,
  canViewHistory: true,
  maxAttachments: 2,
  maxBytes: 1024,
}

const recipient = {
  recipientId: 'contact',
  name: 'Test recipient',
  address: 'contact@example.test',
  subject: 'Proposal',
  message: 'Original',
  valid: true,
}

const button = (name: string) => page.getByRole('button', { name, exact: true })

async function waitForDrawer() {
  const panel = page.getByTestId('drawer-panel').element()
  await vi.waitFor(() => expect(panel.getBoundingClientRect().right).toBeLessThanOrEqual(window.innerWidth))
}

async function prepare() {
  await expect.element(button('Prepare')).toBeEnabled()
  await waitForDrawer()
  await button('Prepare').click()
}

beforeEach(() => {
  vi.clearAllMocks()
  gateway.post.mockReset()
  gateway.attachments.mockReset()
  gateway.attachments.mockResolvedValue({ items: [], nextCursor: null })
})

test('opens the current scenario in the platform listbox and keeps the drawer open on Escape', async () => {
  const close = vi.fn()
  await render(NgbCommunicationComposer, {
    props: { target, capabilities, uploadAllowed: false, onClose: close },
  })

  const scenario = button('Scenario')
  await expect.element(scenario).toHaveTextContent('Proposal')
  await scenario.click()
  const list = page.getByRole('listbox')
  await expect.element(list).toBeVisible()
  await expect.element(list.getByRole('option', { name: /Proposal/ })).toHaveAttribute('aria-selected', 'true')
  await expect.element(list).toHaveFocus()
  await userEvent.keyboard('{Escape}')
  await expect.element(list).not.toBeInTheDocument()
  await expect.element(scenario).toHaveFocus()
  expect(close).not.toHaveBeenCalled()
  expect(gateway.post).not.toHaveBeenCalled()
})

test('confirms an isolated preview and reuses the intent after a lost HTTP response', async () => {
  gateway.post.mockResolvedValueOnce({ recipients: [recipient], version: 'v1' })
    .mockResolvedValueOnce({ confirmation: 'confirmed', recipients: [{ ...recipient, html: '<p>Original</p>' }], files: [] })
    .mockRejectedValueOnce(new Error('Response lost'))
    .mockResolvedValueOnce({ deliveryIds: ['queued'] })
  await render(NgbCommunicationComposer, { props: { target, capabilities, uploadAllowed: false } })
  await prepare()
  await vi.waitFor(() => expect(gateway.attachments).toHaveBeenCalledTimes(1))
  await button('Preview').click()
  await expect.element(button('Confirm and queue')).toBeVisible()
  const frame = document.querySelector('iframe[title="Message preview"]')
  expect(frame?.getAttribute('sandbox')).toBe('')
  expect(frame?.getAttribute('srcdoc')).toContain("default-src 'none'")
  await button('Confirm and queue').click()
  await expect.element(page.getByRole('alert')).toBeVisible()
  await button('Confirm and queue').click()
  await expect.element(page.getByText('Queued for sending')).toBeVisible()
  expect(gateway.post.mock.calls[2]?.[1]).toEqual(gateway.post.mock.calls[3]?.[1])
  expect(gateway.post.mock.calls[3]?.[1]).toMatchObject({
    confirmation: 'confirmed',
    requestId: expect.any(String),
    request: { version: 'v1', attachments: [] },
  })
})

test('keeps the isolated email and attachment readable when the open drawer changes theme', async () => {
  const html = '<!doctype html><html><body><main>Hello Test recipient,<br>Payment reminder</main></body></html>'
  const file = { id: 'file', name: 'Statement.pdf', size: 500, generated: false }
  gateway.post.mockResolvedValueOnce({ recipients: [recipient], version: 'v1' })
    .mockResolvedValueOnce({ confirmation: 'confirmed', recipients: [{ ...recipient, html }], files: [file] })

  const root = document.documentElement
  const wasDark = root.classList.contains('dark')
  root.classList.add('dark')
  try {
    await render(NgbCommunicationComposer, { props: { target, capabilities, uploadAllowed: false } })
    await prepare()
    await button('Preview').click()
    const attachment = page.getByRole('button', { name: /Statement.pdf/ })
    await expect.element(attachment).toBeVisible()
    const frame = document.querySelector<HTMLIFrameElement>('iframe[title="Message preview"]')!

    for (const dark of [true, false, true]) {
      root.classList.toggle('dark', dark)
      await vi.waitFor(() => {
        const style = getComputedStyle(frame)
        expect(style.colorScheme).toBe(dark ? 'dark' : 'light')
        expect(style.color).toBe(getComputedStyle(document.body).color)
        expect(style.backgroundColor).toBe(dark ? getComputedStyle(document.body).backgroundColor : 'rgb(255, 255, 255)')
        expect(frame.srcdoc).toContain(`color:${style.color};background:${style.backgroundColor}`)
        expect(frame.srcdoc).toContain(html)
        expect(getComputedStyle(attachment.element()).color).toBe(dark ? 'rgb(147, 197, 253)' : 'rgb(11, 60, 93)')
      })
    }
  } finally {
    root.classList.toggle('dark', wasDark)
  }
})

test('loads one page of files at a time and applies the total size across both sources', async () => {
  gateway.post.mockResolvedValueOnce({ recipients: [recipient], version: 'v1' })
    .mockResolvedValueOnce({ id: 'generated', name: 'Quote.xlsx', size: 1024, generated: true })
  gateway.attachments.mockResolvedValueOnce({
    items: [{ id: 'file', fileName: 'Details.txt', sizeBytes: 1 }],
    nextCursor: 'next',
  })
  await render(NgbCommunicationComposer, { props: { target, capabilities, uploadAllowed: false } })
  await prepare()
  await vi.waitFor(() => expect(gateway.attachments).toHaveBeenCalledTimes(1))
  await expect.element(button('Show more attachments')).toBeVisible()
  expect(gateway.attachments).toHaveBeenCalledTimes(1)
  await button('Show more attachments').click()
  expect(gateway.attachments).toHaveBeenLastCalledWith(target, 'next', expect.any(AbortSignal))
  await button('Generate XLSX').click()
  await expect.element(button('Preview')).toBeEnabled()
  await page.getByRole('checkbox', { name: /Details.txt/ }).click()
  await expect.element(button('Preview')).toBeDisabled()
  await page.getByRole('checkbox', { name: /Details.txt/ }).click()
  await expect.element(button('Preview')).toBeEnabled()
})

test('keeps edits separate and invalidates the preview after changing the recipient selection', async () => {
  const manual = { ...recipient, recipientId: null, name: '', address: '' }
  const reviewer = { ...manual, name: 'Reviewer', address: 'review@example.test', message: 'Please review' }
  const file = { id: 'file', name: 'Report.txt', size: 4, generated: false }
  gateway.post.mockResolvedValueOnce({ recipients: [recipient], manual, version: 'v2' })
    .mockResolvedValueOnce({ confirmation: 'first', recipients: [recipient, reviewer], files: [file] })
    .mockResolvedValueOnce({ confirmation: 'second', recipients: [reviewer], files: [] })
    .mockResolvedValueOnce({ deliveryIds: ['queued'] })
  const navigate = vi.fn()
  const close = vi.fn()
  await render(NgbCommunicationComposer, {
    props: { target, capabilities, uploadAllowed: false, onNavigate: navigate, onClose: close },
  })
  await prepare()
  await button('Add recipient').click()
  await page.getByRole('textbox', { name: 'Name' }).fill(reviewer.name)
  await page.getByRole('textbox', { name: 'Address' }).fill(reviewer.address)
  await page.getByRole('textbox', { name: 'Message' }).nth(1).fill(reviewer.message)
  await button('Preview').click()
  expect(gateway.post.mock.calls[1]?.[1].recipients).toMatchObject([
    { address: recipient.address, message: recipient.message },
    { address: reviewer.address, message: reviewer.message },
  ])
  await button('Recipient').click()
  await page.getByRole('option', { name: reviewer.address, exact: true }).click()
  await expect.element(button('Recipient')).toHaveTextContent(reviewer.address)
  expect(close).not.toHaveBeenCalled()
  await expect.element(page.getByText(reviewer.message)).toBeVisible()
  await button('Report.txt · 4 bytes').click()
  expect(gateway.download).toHaveBeenCalledWith(file, false, expect.any(AbortSignal))
  await button('Edit').click()
  await page.getByRole('checkbox', { name: recipient.name }).click()
  await button('Preview').click()
  await button('Confirm and queue').click()
  expect(gateway.post.mock.calls[3]?.[1]).toMatchObject({
    confirmation: 'second',
    request: { recipients: [{ address: reviewer.address }] },
  })
  await button('Communications').click()
  expect(navigate).toHaveBeenCalledWith('/communications?kind=Document&typeCode=example.quote&id=quote')
  await button('Done').click()
  expect(close).toHaveBeenCalledOnce()
})

test('requires a valid period and a new workbook after a date change', async ({ onTestFinished }) => {
  vi.useFakeTimers({ toFake: ['Date'] })
  onTestFinished(() => {
    vi.useRealTimers()
  })
  vi.setSystemTime(new Date(2026, 2, 15, 12))

  const scenario = { ...capabilities.scenarios[0]!, requiresPeriod: true, generatedFileRequired: true }
  const options = { ...capabilities, scenarios: [scenario], canAttach: false }
  gateway.post.mockResolvedValueOnce({ recipients: [recipient, { ...recipient, name: 'Unavailable', valid: false }] })
    .mockResolvedValueOnce({ id: 'statement', name: 'Statement.xlsx', size: 1, generated: true })
    .mockResolvedValueOnce({ recipients: [recipient] })
  await render(NgbCommunicationComposer, { props: { target, capabilities: options, uploadAllowed: false } })
  await waitForDrawer()
  await expect.element(button('Prepare')).toBeDisabled()
  await button('From').click()
  await expect.element(button('Today')).toBeVisible()
  await button('2').click()
  await button('Through').click()
  await button('1').click()
  await expect.element(button('Prepare')).toBeDisabled()
  await button('Through').click()
  await button('28').click()
  await expect.element(button('Prepare')).toBeEnabled()
  await button('From').click()
  await button('Clear').click()
  await expect.element(button('Prepare')).toBeDisabled()
  await button('From').click()
  await button('1').click()
  await expect.element(button('From')).toHaveTextContent('03/01/2026')
  await expect.element(button('Through')).toHaveTextContent('03/28/2026')
  expect(gateway.post).not.toHaveBeenCalled()

  await prepare()
  await expect.element(page.getByRole('checkbox', { name: 'Unavailable' })).toBeDisabled()
  await expect.element(button('Preview')).toBeDisabled()
  await button('Generate XLSX').click()
  await expect.element(button('Preview')).toBeEnabled()
  await button('Through').click()
  await button('31').click()
  await prepare()
  await expect.element(button('Preview')).toBeDisabled()
  expect(gateway.post).toHaveBeenLastCalledWith('/api/communications/prepare', expect.objectContaining({
    from: '2026-03-01', to: '2026-03-31',
  }), { signal: expect.any(AbortSignal) })
  expect(gateway.attachments).not.toHaveBeenCalled()
})

test('checks the remaining upload budget before storing and selecting the attachment', async () => {
  gateway.post.mockResolvedValueOnce({ recipients: [recipient] })
  gateway.requestUpload.mockResolvedValue({ attachmentId: 'new' })
  gateway.complete.mockResolvedValue({ id: 'new', fileName: 'Terms.txt', sizeBytes: 5 })
  await render(NgbCommunicationComposer, { props: { target, capabilities, uploadAllowed: true } })
  await prepare()
  await expect.element(button('Upload and Attach')).toBeVisible()
  const input = document.querySelector('input[type="file"]') as HTMLInputElement
  const browse = vi.spyOn(input, 'click').mockImplementation(() => {})
  await button('Upload and Attach').click()
  expect(browse).toHaveBeenCalledOnce()
  browse.mockRestore()
  const choose = (file?: File) => {
    const data = new DataTransfer()
    if (file) data.items.add(file)
    input.files = data.files
    input.dispatchEvent(new Event('change', { bubbles: true }))
  }
  choose()
  choose(new File([new Uint8Array(1025)], 'Large.bin'))
  await expect.element(page.getByRole('alert')).toHaveTextContent('exceeds the remaining attachment allowance')
  expect(gateway.requestUpload).not.toHaveBeenCalled()
  choose(new File(['Terms'], 'Terms.txt'))
  await expect.element(page.getByRole('checkbox', { name: /Terms.txt/ })).toBeChecked()
  expect(gateway.upload).toHaveBeenCalledOnce()
  expect(gateway.complete).toHaveBeenCalledWith('new', expect.any(AbortSignal))
})

test('changing scenarios clears unsent messages and uses the new scenario and subject', async () => {
  const alternate = { ...capabilities.scenarios[0]!, code: 'plain', label: 'Follow up', generatedFile: false }
  gateway.post.mockResolvedValueOnce({ recipients: [recipient], version: 'first' })
    .mockResolvedValueOnce({ recipients: [recipient], version: 'second' })
    .mockResolvedValueOnce({ recipients: [recipient], files: [], confirmation: 'checked' })
  await render(NgbCommunicationComposer, {
    props: {
      target,
      capabilities: { ...capabilities, scenarios: [...capabilities.scenarios, alternate], canAttach: false },
      uploadAllowed: false,
    },
  })
  await prepare()
  const subject = page.getByRole('textbox', { name: 'Subject' })
  await subject.fill('Do not carry this over')
  await button('Scenario').click()
  await expect.element(page.getByRole('listbox')).toHaveFocus()
  await userEvent.keyboard('{ArrowDown}{Enter}')
  await expect.element(button('Scenario')).toHaveTextContent(alternate.label)
  await expect.element(subject).not.toBeInTheDocument()
  await prepare()
  await expect.element(subject).toHaveValue(recipient.subject)
  await subject.fill('Follow up tomorrow')
  await expect.element(button('Generate XLSX')).not.toBeInTheDocument()
  await button('Preview').click()
  expect(gateway.post.mock.calls[2]?.[1]).toMatchObject({
    version: 'second',
    scenario: { definition: 'plain' },
    recipients: [{ subject: 'Follow up tomorrow' }],
    generatedFileId: null,
  })
})

test('switching channels filters scenarios and discards the old draft and files', async () => {
  const alert = {
    ...capabilities.scenarios[0]!,
    code: 'alert',
    label: 'Alert',
    channel: 'custom.delivery',
    channelLabel: 'Team chat',
    allowsAttachments: false,
    generatedFile: false,
    subjectLabel: 'Title',
    customRecipient: false,
  }
  const alternate = { ...alert, code: 'reminder', label: 'Reminder' }
  const options = { ...capabilities, scenarios: [...capabilities.scenarios, alert, alternate] }
  const linked = { ...recipient, address: null, subject: 'New title' }
  gateway.post.mockResolvedValueOnce({ recipients: [recipient], version: 'first' })
    .mockResolvedValueOnce({ id: 'workbook', name: 'Report.xlsx', size: 1, generated: true })
    .mockResolvedValueOnce({ recipients: [linked], version: 'second' })
    .mockResolvedValueOnce({ confirmation: 'checked', recipients: [linked], files: [] })
  gateway.attachments.mockResolvedValueOnce({
    items: [{ id: 'file', fileName: 'Details.txt', sizeBytes: 1 }],
    nextCursor: null,
  })
  await render(NgbCommunicationComposer, { props: { target, capabilities: options, uploadAllowed: true } })
  await prepare()
  await page.getByRole('textbox', { name: 'Subject' }).fill('Private draft')
  await page.getByRole('checkbox', { name: /Details.txt/ }).click()
  await button('Generate XLSX').click()
  await expect.element(button('Regenerate XLSX')).toBeVisible()
  await button('Channel').click()
  await expect.element(page.getByRole('option', { name: 'Team chat' })).toBeVisible()
  expect(page.getByRole('option').elements()).toHaveLength(2)
  await page.getByRole('option', { name: 'Team chat' }).click()
  await expect.element(button('Scenario')).toHaveTextContent('Alert')
  await expect.element(button('Generate XLSX')).not.toBeInTheDocument()
  await expect.element(page.getByRole('textbox', { name: 'Subject' })).not.toBeInTheDocument()
  await button('Scenario').click()
  await expect.element(page.getByRole('option', { name: 'Proposal' })).not.toBeInTheDocument()
  await page.getByRole('option', { name: 'Reminder' }).click()
  await prepare()
  await expect.element(page.getByRole('textbox', { name: 'Title' })).toHaveValue('New title')
  await expect.element(button('Upload and Attach')).not.toBeInTheDocument()
  await button('Preview').click()
  await expect.element(button('Confirm and queue')).toBeVisible()
  expect(gateway.attachments).toHaveBeenCalledOnce()
  expect(gateway.post.mock.calls[3]?.[1]).toMatchObject({
    version: 'second',
    scenario: { definition: 'reminder', from: null, to: null },
    recipients: [{ subject: 'New title', address: null }],
    attachments: [],
    generatedFileId: null,
  })
})

test('manual SMS requires a selected recipient and never reads email attachments', async () => {
  const scenario = {
    ...capabilities.scenarios[0]!,
    channel: 'Sms',
    channelLabel: 'SMS',
    addressInputType: 'tel',
    subjectLabel: null,
    allowsAttachments: false,
    generatedFile: false,
  }
  const manual = { ...recipient, recipientId: null, name: '', address: '', subject: '' }
  gateway.post.mockResolvedValueOnce({ recipients: [], manual, version: 'sms' })
    .mockResolvedValueOnce({ recipients: [manual], files: [], confirmation: 'checked' })
  await render(NgbCommunicationComposer, {
    props: { target, capabilities: { ...capabilities, scenarios: [scenario] }, uploadAllowed: true },
  })
  await expect.element(page.getByText('Send Message', { exact: true })).toBeVisible()
  await prepare()
  await expect.element(page.getByText('No linked recipient available.')).toBeVisible()
  await expect.element(button('Preview')).toBeDisabled()
  await button('Add recipient').click()
  const phone = page.getByRole('textbox', { name: 'Address' })
  await expect.element(phone).toHaveAttribute('type', 'tel')
  await phone.fill('+12025550123')
  await expect.element(page.getByRole('textbox', { name: 'Subject' })).not.toBeInTheDocument()
  await button('Preview').click()
  expect(gateway.post.mock.calls[1]?.[1].recipients).toMatchObject([{ address: '+12025550123' }])
  expect(gateway.attachments).not.toHaveBeenCalled()
})

test('coalesces rapid prepare actions and ignores a late error after unmount', async () => {
  const pending = Promise.withResolvers<never>()
  gateway.post.mockReturnValueOnce(pending.promise)
  const view = await render(NgbCommunicationComposer, {
    props: { target, capabilities, uploadAllowed: false },
  })
  await expect.element(button('Prepare')).toBeEnabled()
  const prepareButton = button('Prepare').element() as HTMLButtonElement
  prepareButton.click()
  prepareButton.click()
  await expect.element(button('Prepare')).toBeDisabled()
  await expect.element(button('Scenario')).toBeDisabled()
  expect(gateway.post).toHaveBeenCalledOnce()
  const signal = gateway.post.mock.calls[0]?.[2].signal
  await view.unmount()
  expect(signal.aborted).toBe(true)
  pending.reject(new Error('Expired draft'))
  await expect.element(page.getByText('Expired draft')).not.toBeInTheDocument()
})

test('disables prepare when the selected channel has no eligible scenario', async () => {
  await render(NgbCommunicationComposer, {
    props: { target, capabilities: { ...capabilities, scenarios: [] }, uploadAllowed: false },
  })

  await expect.element(button('Scenario')).toBeDisabled()
  await expect.element(button('Prepare')).toBeDisabled()
  expect(gateway.post).not.toHaveBeenCalled()
})

test('rejects stale recipient and confirmation clicks during scenario and preview changes', async () => {
  const second = { ...capabilities.scenarios[0]!, code: 'other', label: 'Other' }
  const manual = { ...recipient, recipientId: null, name: '', address: '' }
  gateway.post.mockResolvedValueOnce({ recipients: [recipient], manual, version: 'v1' })
    .mockResolvedValueOnce({ recipients: [recipient], version: 'v2' })
    .mockResolvedValueOnce({ recipients: [recipient], files: [], confirmation: 'old' })
  await render(NgbCommunicationComposer, {
    props: {
      target,
      capabilities: { ...capabilities, scenarios: [...capabilities.scenarios, second] },
      uploadAllowed: false,
    },
  })
  await prepare()
  await expect.element(button('Add recipient')).toBeVisible()
  const add = button('Add recipient').element() as HTMLButtonElement
  await button('Scenario').click()
  const other = page.getByRole('option', { name: second.label, exact: true })
  await expect.element(other).toBeVisible()
  const option = other.element() as HTMLElement
  option.click()
  add.click()

  await prepare()
  await expect.element(page.getByText('Custom recipient')).not.toBeInTheDocument()
  await button('Preview').click()
  await expect.element(button('Edit')).toBeEnabled()
  const edit = button('Edit').element() as HTMLButtonElement
  const confirm = button('Confirm and queue').element() as HTMLButtonElement
  edit.click()
  confirm.click()
  await expect.element(button('Preview')).toBeEnabled()
  expect(gateway.post.mock.calls.map(call => call[0].split('/').at(-1))).toEqual(['prepare', 'prepare', 'preview'])
})

test('dismisses the date picker without closing the drawer or preparing a message', async () => {
  const close = vi.fn()
  const scenario = { ...capabilities.scenarios[0]!, requiresPeriod: true }
  const options = { ...capabilities, scenarios: [scenario] }
  await render(NgbCommunicationComposer, {
    props: { target, capabilities: options, uploadAllowed: false, onClose: close },
  })
  await waitForDrawer()
  await button('From').click()
  await expect.element(button('Today')).toBeVisible()
  await userEvent.keyboard('{Escape}')
  await expect.element(button('Today')).not.toBeInTheDocument()
  await expect.element(button('From')).toHaveFocus()
  expect(close).not.toHaveBeenCalled()
  expect(gateway.post).not.toHaveBeenCalled()
})

test('allows a period without a workbook on a server without the new flags', async () => {
  const scenario = { ...capabilities.scenarios[0]!, requiresPeriod: true, generatedFile: false }
  const options = { ...capabilities, scenarios: [scenario], canAttach: false }
  gateway.post.mockResolvedValueOnce({ version: 'v1', recipients: [recipient] })
  await render(NgbCommunicationComposer, { props: { target, capabilities: options, uploadAllowed: false } })
  await waitForDrawer()
  await button('From').click()
  await expect.element(button('Today')).toBeVisible()
  await button('Today').click()
  await button('Through').click()
  await button('Today').click()
  await prepare()
  await expect.element(button('Preview')).toBeEnabled()
  await expect.element(button('Generate XLSX')).not.toBeInTheDocument()
})

test('reuses the request ID after a lost reply and an unchanged edit', async () => {
  const preview = { confirmation: 'unchanged', recipients: [recipient], files: [] }
  gateway.post.mockResolvedValueOnce({ recipients: [recipient], version: 'v1' })
    .mockResolvedValueOnce(preview).mockRejectedValueOnce(new Error('Reply lost'))
    .mockResolvedValueOnce(preview).mockResolvedValueOnce({ deliveryIds: ['new'] })
  await render(NgbCommunicationComposer, { props: { target, capabilities, uploadAllowed: false } })
  await prepare()
  await button('Preview').click()
  await button('Confirm and queue').click()
  await expect.element(page.getByRole('alert')).toBeVisible()
  await button('Edit').click()
  await button('Preview').click()
  await button('Confirm and queue').click()
  const sends = gateway.post.mock.calls.filter(call => call[0] === '/api/communications/send').map(call => call[1])
  expect(sends).toHaveLength(2)
  expect(sends[0].request).toEqual(sends[1].request)
  expect(sends[0].confirmation).toEqual(sends[1].confirmation)
  expect(sends[0].requestId).toEqual(sends[1].requestId)
})

test('requires a mandatory workbook even when the scenario has no dates', async () => {
  const scenario = { ...capabilities.scenarios[0]!, generatedFileRequired: true }
  gateway.post.mockResolvedValueOnce({ version: 'v1', recipients: [recipient] })
    .mockResolvedValueOnce({ id: 'report', name: 'Report.xlsx', size: 10, generated: true })
  await render(NgbCommunicationComposer, {
    props: { target, capabilities: { ...capabilities, scenarios: [scenario] }, uploadAllowed: false },
  })
  await prepare()
  await expect.element(button('Preview')).toBeDisabled()
  await button('Generate XLSX').click()
  await expect.element(button('Preview')).toBeEnabled()
})

test('honors a provider that does not accept attachments even with object permissions', async () => {
  const scenario = { ...capabilities.scenarios[0]!, generatedFile: false, allowsAttachments: false }
  gateway.post.mockResolvedValueOnce({ version: 'v1', recipients: [recipient] })
  await render(NgbCommunicationComposer, {
    props: { target, capabilities: { ...capabilities, scenarios: [scenario] }, uploadAllowed: true },
  })
  await prepare()
  await expect.element(button('Preview')).toBeEnabled()
  await expect.element(button('Upload and Attach')).not.toBeInTheDocument()
  expect(gateway.attachments).not.toHaveBeenCalled()
})

test('keeps the draft usable while the optional file list is pending or unavailable', async () => {
  const pending = Promise.withResolvers<never>()
  gateway.attachments.mockReturnValueOnce(pending.promise)
  gateway.post.mockResolvedValueOnce({ version: 'v1', recipients: [recipient] })
  await render(NgbCommunicationComposer, { props: { target, capabilities, uploadAllowed: false } })
  await prepare()
  await expect.element(button('Preview')).toBeEnabled()
  pending.reject(new Error('Files offline'))
  await expect.element(page.getByRole('alert')).toHaveTextContent('Files offline')
  await expect.element(button('Preview')).toBeEnabled()
  await button('Retry attachments').click()
  await expect.element(page.getByRole('alert')).not.toBeInTheDocument()
  expect(gateway.attachments).toHaveBeenCalledTimes(2)
  expect(gateway.post).toHaveBeenCalledOnce()
})

test('retries only verification and notifies the owner after a confirmed attachment', async () => {
  const changed = vi.fn()
  gateway.post.mockResolvedValueOnce({ version: 'v1', recipients: [recipient] })
  gateway.requestUpload.mockResolvedValueOnce({ attachmentId: 'pending' })
  gateway.complete.mockRejectedValueOnce(new Error('Lost reply'))
    .mockResolvedValueOnce({ id: 'pending', fileName: 'Note.txt', sizeBytes: 4 })
  await render(NgbCommunicationComposer, {
    props: { target, capabilities, uploadAllowed: true, onAttachmentsChanged: changed },
  })
  await prepare()
  await expect.element(button('Upload and Attach')).toBeEnabled()
  const input = document.querySelector('input[type=file]') as HTMLInputElement
  const data = new DataTransfer()
  data.items.add(new File(['Note'], 'Note.txt'))
  input.files = data.files
  input.dispatchEvent(new Event('change', { bubbles: true }))
  await expect.element(button('Retry verification')).toBeEnabled()
  expect(changed).not.toHaveBeenCalled()
  await button('Retry verification').click()
  await expect.element(page.getByRole('checkbox', { name: /Note.txt/ })).toBeChecked()
  expect(changed).toHaveBeenCalledOnce()
  expect(gateway.requestUpload).toHaveBeenCalledOnce()
  expect(gateway.upload).toHaveBeenCalledOnce()
  expect(gateway.complete.mock.calls.map(call => call[0])).toEqual(['pending', 'pending'])
})
