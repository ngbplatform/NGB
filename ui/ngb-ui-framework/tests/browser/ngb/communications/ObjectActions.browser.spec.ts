import { defineComponent, h, nextTick, ref } from 'vue'
import { page } from 'vitest/browser'
import { beforeEach, expect, test, vi } from 'vitest'
import { render } from 'vitest-browser-vue'
import NgbObjectContent from '../../../../src/ngb/object-actions/NgbObjectContent.vue'
import type { BusinessObjectRef } from '../../../../src/ngb/business-objects/types'
import type { CommunicationCapabilities } from '../../../../src/ngb/communications/types'

const profile = vi.hoisted(() => ({
  get: vi.fn(),
  post: vi.fn(),
  load: vi.fn(),
  summary: vi.fn(),
  withFiles: false,
  enabled: true,
  current: { isActive: true, isBootstrapAdmin: true },
  isActive: true,
  hasPermission: vi.fn(),
}))

vi.mock('../../../../src/ngb/features/useFeatureStore', () => ({
  useFeatureStore: () => ({
    isEnabled: (key: string) => (profile.enabled && key === 'Communications') || (profile.withFiles && key === 'Attachments'),
    load: profile.load,
  }),
}))
vi.mock('../../../../src/ngb/business-objects/api', () => ({
  contentApi: {
    summary: profile.summary,
    attachments: async () => ({ items: [], nextCursor: null }),
    requestUpload: async () => ({ attachmentId: 'new' }),
    complete: async () => ({ id: 'new', fileName: 'Note.txt', sizeBytes: 4 }),
  },
  uploadBytes: vi.fn(),
  startAttachmentDownload: vi.fn(),
}))
vi.mock('../../../../src/ngb/security/useAccessStore', () => ({ useAccessStore: () => profile }))
vi.mock('../../../../src/ngb/communications/api', () => ({
  capabilities: profile.get,
  prepare: profile.post,
  preview: profile.post,
  send: profile.post,
  generate: vi.fn(),
  downloadSnapshot: vi.fn(),
}))

const target: BusinessObjectRef = { kind: 'Document', typeCode: 'example.quote', id: 'first' }
const options: CommunicationCapabilities = {
  scenarios: [{
    channel: 'Email',
    allowsAttachments: true,
    subjectLabel: 'Subject',
    code: 'proposal',
    label: 'Proposal',
    requiresPeriod: false,
    generatedFile: true,
    customRecipient: true,
  }],
  canAttach: false,
  canViewHistory: true,
  maxAttachments: 10,
  maxBytes: 1024,
}

const button = (name: string) => page.getByRole('button', { name, exact: true })

function mountHeader() {
  const navigate = vi.fn()
  const record = ref(target)
  const dirty = ref(false)
  const saving = ref(false)
  const revision = ref(1)
  const child = ref<InstanceType<typeof NgbObjectContent>>()
  const host = defineComponent({
    setup: () => () => h('header', [
      h(NgbObjectContent, {
        ref: child,
        target: record.value,
        dirty: dirty.value,
        objectBusy: saving.value,
        revision: revision.value,
        onNavigate: navigate,
      }),
      ...(child.value?.actionGroups ?? []).flatMap(group => group.items.map(item =>
        h('button', { disabled: item.disabled, onClick: () => child.value?.handleAction(item.key) }, item.title))),
    ]),
  })
  render(host)
  return { navigate, record, dirty, saving, revision, child }
}

beforeEach(() => {
  profile.withFiles = false
  profile.enabled = true
  profile.current.isBootstrapAdmin = true
  profile.post.mockReset()
  profile.get.mockReset().mockResolvedValue(options)
  profile.hasPermission.mockReset().mockReturnValue(false)
})

test('offers one send action for all channels and hides the picker for a single channel', async () => {
  const scenario = options.scenarios[0]!
  profile.get.mockResolvedValueOnce({
    ...options,
    scenarios: [scenario, { ...scenario, code: 'alert', channel: 'Custom', channelLabel: 'Team chat' }],
  })
  const { child, record } = mountHeader()

  await expect.element(button('Send Message')).toBeEnabled()
  const group = child.value?.actionGroups.find(item => item.key === 'communications')
  expect(group?.items.map(item => item.key)).toEqual(['communications.send', 'communications.history'])
  await button('Send Message').click()
  await expect.element(button('Channel')).toBeVisible()
  await button('Close').click()

  record.value = { ...target, id: 'single' }
  await vi.waitFor(() => expect(profile.get).toHaveBeenCalledTimes(2))
  await button('Send Message').click()
  await expect.element(button('Scenario')).toBeVisible()
  await expect.element(button('Channel')).not.toBeInTheDocument()
})

test('hides the whole group when a different record has no scenarios or visible history', async () => {
  const { child, record, navigate } = mountHeader()
  await expect.element(button('Communications')).toBeEnabled()
  profile.get.mockResolvedValueOnce({ ...options, scenarios: [], canViewHistory: false })
  record.value = { ...target, id: 'unrelated' }

  await vi.waitFor(() => expect(profile.get).toHaveBeenCalledTimes(2))
  await expect.element(button('Communications')).not.toBeInTheDocument()
  await expect.element(button('Send Message')).not.toBeInTheDocument()
  expect(child.value?.actionGroups.some(group => group.key === 'communications')).toBe(false)
  child.value?.handleAction('communications.history')
  expect(navigate).not.toHaveBeenCalled()
})

test('does not request or show communication actions when disabled even for an administrator', async () => {
  profile.enabled = false
  const { child } = mountHeader()
  await nextTick()
  expect(profile.get).not.toHaveBeenCalled()
  expect(child.value?.actionGroups.some(group => group.key === 'communications')).toBe(false)
})

test('hides stale channels on object changes and limits a reader to the authorized history', async () => {
  const pending = Promise.withResolvers<CommunicationCapabilities>()
  profile.get.mockReturnValueOnce(pending.promise)
    .mockResolvedValueOnce({ ...options, scenarios: [] })
    .mockRejectedValueOnce(new Error('Object unavailable'))
  const { record, navigate } = mountHeader()
  await vi.waitFor(() => expect(profile.get).toHaveBeenCalledOnce())
  profile.current.isBootstrapAdmin = false
  profile.hasPermission.mockImplementation((code: string) => code === 'catalog.example.contact.view_communications')
  record.value = { kind: 'CatalogItem', typeCode: 'example.contact', id: 'second' }
  await expect.element(button('Communications')).toBeVisible()
  expect(profile.get.mock.calls[0]?.[1].aborted).toBe(true)
  pending.resolve(options)
  await button('Communications').click()
  expect(navigate).toHaveBeenCalledWith(expect.stringMatching(/\/communications\?.*id=second$/))
  await expect.element(button('Send Message')).not.toBeInTheDocument()
  record.value = { ...record.value, id: 'third' }
  await vi.waitFor(() => expect(profile.get).toHaveBeenCalledTimes(3))
  await expect.element(button('Communications')).not.toBeInTheDocument()
  record.value = { ...target, id: 'fourth' }
  await vi.waitFor(() => expect(profile.hasPermission).toHaveBeenCalledWith('document.example.quote.view_communications'))
  expect(profile.get).toHaveBeenCalledTimes(3)
})

test('closes a real composer when the record becomes dirty and disables sending until saved', async () => {
  profile.current.isBootstrapAdmin = false
  profile.hasPermission.mockImplementation((code: string) => code === 'document.example.quote.send_communication')
  const { dirty, child } = mountHeader()
  await button('Send Message').click()
  await expect.element(button('Prepare')).toBeVisible()
  dirty.value = true
  await expect.element(button('Send Message (save changes first)')).toBeDisabled()
  await expect.element(button('Prepare')).not.toBeInTheDocument()
  child.value?.handleAction('communications.send')
  await expect.element(button('Prepare')).not.toBeInTheDocument()
  dirty.value = false
  await expect.element(button('Send Message')).toBeEnabled()
  expect(profile.get).toHaveBeenCalledOnce()
  await expect.element(button('Prepare')).not.toBeInTheDocument()
})

test('ignores unavailable history and closes the composer before opening the saved object history', async () => {
  const contact = {
    recipientId: 'contact',
    name: 'Reader',
    address: 'contact@example.test',
    subject: 'Quote',
    message: 'Hello',
    valid: true,
  }
  profile.get.mockResolvedValueOnce({ ...options, canViewHistory: false })
  profile.post.mockResolvedValueOnce({ recipients: [contact], version: 'first' })
    .mockResolvedValueOnce({ recipients: [contact], files: [], confirmation: 'confirmed' })
    .mockResolvedValueOnce({ deliveryIds: ['copy'] })
  const { record, child, navigate } = mountHeader()
  await expect.element(button('Send Message')).toBeEnabled()
  child.value?.handleAction('communications.unsupported')
  await nextTick()
  await expect.element(button('Prepare')).not.toBeInTheDocument()
  child.value?.handleAction('communications.history')
  expect(navigate).not.toHaveBeenCalled()
  await button('Send Message').click()
  await expect.element(button('Prepare')).toBeVisible()
  await button('Close').click()
  await expect.element(button('Prepare')).not.toBeInTheDocument()
  record.value = { ...target, id: 'second' }
  await expect.element(button('Communications')).toBeEnabled()
  await button('Send Message').click()
  await expect.element(button('Prepare')).toBeEnabled()
  const panel = page.getByTestId('drawer-panel')
  await vi.waitFor(() => expect(panel.element().getBoundingClientRect().right).toBeLessThanOrEqual(window.innerWidth))
  await button('Prepare').click()
  await button('Preview').click()
  await button('Confirm and queue').click()
  await panel.getByRole('button', { name: 'Communications' }).click()
  await expect.element(panel).not.toBeInTheDocument()
  expect(navigate).toHaveBeenCalledExactlyOnceWith(expect.stringMatching(/\/communications\?.*id=second$/))
})

test('refreshes capabilities once after a save and revision change for the same object', async () => {
  const { saving, revision } = mountHeader()
  await expect.element(button('Send Message')).toBeEnabled()
  saving.value = true
  await expect.element(button('Send Message')).not.toBeInTheDocument()
  revision.value++
  await nextTick()
  expect(profile.get).toHaveBeenCalledOnce()
  profile.get.mockResolvedValueOnce({ ...options, scenarios: [] })
  saving.value = false
  await expect.element(button('Communications')).toBeEnabled()
  await expect.element(button('Send Message')).not.toBeInTheDocument()
  expect(profile.get).toHaveBeenCalledTimes(2)
})

test('refreshes the object badge after an upload from the composer', async () => {
  profile.withFiles = true
  profile.summary.mockResolvedValueOnce({ attachments: 0 }).mockResolvedValueOnce({ attachments: 1 })
  profile.get.mockResolvedValueOnce({ ...options, canAttach: true })
  profile.post.mockResolvedValueOnce({ version: 'v1', recipients: [] })
  const { child } = mountHeader()
  await button('Send Message').click()
  await expect.element(button('Prepare')).toBeEnabled()
  const panel = page.getByTestId('drawer-panel')
  await vi.waitFor(() => expect(panel.element().getBoundingClientRect().right).toBeLessThanOrEqual(window.innerWidth))
  await button('Prepare').click()
  await expect.element(button('Upload and Attach')).toBeEnabled()
  const input = panel.element().querySelector('input[type=file]') as HTMLInputElement
  const data = new DataTransfer()
  data.items.add(new File(['Note'], 'Note.txt'))
  input.files = data.files
  input.dispatchEvent(new Event('change', { bubbles: true }))
  await expect.element(page.getByRole('checkbox', { name: /Note.txt/ })).toBeChecked()
  await button('Close').click()
  const items = child.value?.actionGroups.flatMap(group => group.items)
  expect(items?.find(item => item.key === 'content.attachments')?.badge).toBe(1)
  expect(profile.summary).toHaveBeenCalledTimes(2)
})
