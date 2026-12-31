import { createPinia } from 'pinia'
import { page } from 'vitest/browser'
import { beforeEach, expect, test, vi } from 'vitest'
import { render } from 'vitest-browser-vue'
import NgbNotificationPreferencesPage from '../../../../src/ngb/work-center/NgbNotificationPreferencesPage.vue'

const gateway = vi.hoisted(() => ({
  deliveryEnabled: vi.fn(),
  session: {
    getSnapshot: vi.fn(() => ({ authenticated: true, subject: 'one' })),
    subscribe: vi.fn(),
  },
  load: vi.fn(),
  save: vi.fn(),
  loadDelivery: vi.fn(),
  saveDelivery: vi.fn(),
}))

vi.mock('../../../../src/ngb/work-center/useWorkCenter', () => ({
  useWorkCenterPreferences: () => gateway,
}))

const email = {
  category: 'Billing',
  code: 'due',
  displayName: 'Payment due',
  description: 'Payment notification',
  isEnabled: false,
  userCanDisable: true,
  isMandatory: false,
  channel: 'Email',
  kind: 'Notification',
  version: 7,
}

beforeEach(() => {
  gateway.session.getSnapshot.mockReset()
  gateway.session.subscribe.mockReset()
  gateway.deliveryEnabled.mockReset().mockResolvedValue(true)
  gateway.load.mockReset()
  gateway.save.mockReset()
  gateway.loadDelivery.mockReset()
  gateway.saveDelivery.mockReset()
})

test('renders independent channels and submits only changed versions', async () => {
  gateway.loadDelivery.mockResolvedValue([
    { ...email },
    { ...email, channel: 'InApp', isMandatory: true, isEnabled: true },
    { ...email, code: 'closed', displayName: 'Payment closed', unavailableReason: 'missing_email' },
    { ...email, code: 'assigned', displayName: 'Assignment', channel: 'Sms', channelLabel: 'SMS', userCanDisable: false },
  ])
  await render(NgbNotificationPreferencesPage, { global: { plugins: [createPinia()] } })
  await expect.element(page.getByRole('checkbox', { name: /In-app/ })).toBeDisabled()
  await expect.element(page.getByRole('checkbox', { name: /No valid email/ })).toBeDisabled()
  await expect.element(page.getByRole('checkbox', { name: /SMS · Managed by administrator/ })).toBeDisabled()
  await page.getByRole('checkbox', { name: /Payment due Email/ }).click()
  await page.getByRole('button', { name: 'Save preferences' }).click()
  await vi.waitFor(() => expect(gateway.saveDelivery).toHaveBeenCalledWith([
    { code: 'due', channel: 'Email', isEnabled: true, version: 7 },
  ]))
  expect(gateway.load).not.toHaveBeenCalled()
  expect(gateway.save).not.toHaveBeenCalled()
})

test('keeps the user selection after a concurrent change and reports a failed save', async () => {
  gateway.loadDelivery.mockResolvedValueOnce([{ ...email }])
  gateway.saveDelivery.mockRejectedValueOnce(new Error('The preference was updated in another tab.'))
  await render(NgbNotificationPreferencesPage, { global: { plugins: [createPinia()] } })
  const toggle = page.getByRole('checkbox')
  await toggle.click()
  await page.getByRole('button', { name: 'Save preferences' }).click()
  await expect.element(page.getByText(/another tab/)).toBeVisible()
  await expect.element(toggle).toBeChecked()
  expect(gateway.loadDelivery).toHaveBeenCalledOnce()
})

test('two save events in the same turn submit only one versioned update', async () => {
  const pending = Promise.withResolvers<void>()
  gateway.loadDelivery.mockResolvedValueOnce([{ ...email }])
    .mockResolvedValueOnce([{ ...email, isEnabled: true, version: 8 }])
  gateway.saveDelivery.mockReturnValueOnce(pending.promise)
  await render(NgbNotificationPreferencesPage, { global: { plugins: [createPinia()] } })
  await page.getByRole('checkbox').click()
  const save = page.getByRole('button', { name: 'Save preferences' }).element() as HTMLButtonElement
  save.click()
  save.click()
  await expect.element(page.getByRole('button', { name: 'Saving…' })).toBeDisabled()
  expect(gateway.saveDelivery).toHaveBeenCalledOnce()
  pending.resolve()
  await vi.waitFor(() => expect(gateway.loadDelivery).toHaveBeenCalledTimes(2))
  await expect.element(page.getByRole('checkbox')).toBeChecked()
})

test.each(['flags', 'legacy'])('blocks stale Email edits when reloading %s fails', async failure => {
  gateway.deliveryEnabled.mockResolvedValueOnce(true)
  if (failure === 'flags') gateway.deliveryEnabled.mockRejectedValueOnce(new Error('Flags unavailable'))
  else gateway.deliveryEnabled.mockResolvedValueOnce(false)
  gateway.loadDelivery.mockResolvedValueOnce([email])
  gateway.load.mockRejectedValueOnce(new Error('Legacy endpoint unavailable'))
  gateway.deliveryEnabled.mockResolvedValueOnce(true)
  gateway.loadDelivery.mockResolvedValueOnce([{ ...email, isEnabled: true, version: 14 }])

  await render(NgbNotificationPreferencesPage)
  const toggle = page.getByRole('checkbox', { name: /Payment due Email/ })
  const save = page.getByRole('button', { name: 'Save preferences' })
  await toggle.click()
  await save.click()
  await expect.element(toggle).toBeDisabled()
  await expect.element(save).toBeDisabled()
  expect(gateway.load).toHaveBeenCalledTimes(failure === 'legacy' ? 1 : 0)
  await page.getByRole('button', { name: 'Reload preferences' }).click()
  await expect.element(toggle).toBeEnabled()
  await toggle.click()
  await save.click()
  expect(gateway.saveDelivery).toHaveBeenLastCalledWith([
    { code: 'due', channel: 'Email', isEnabled: false, version: 14 },
  ])
  expect(gateway.save).not.toHaveBeenCalled()
})

test('disables legacy rows until a failed upgrade to delivery preferences is retried', async () => {
  gateway.deliveryEnabled.mockResolvedValueOnce(false)
  gateway.load.mockResolvedValueOnce([{ ...email, channel: 'InApp' }])
  gateway.loadDelivery.mockRejectedValueOnce(new Error('Offline')).mockResolvedValueOnce([email])
  await render(NgbNotificationPreferencesPage)
  await page.getByRole('checkbox').click()
  await page.getByRole('button', { name: 'Save preferences' }).click()
  await expect.element(page.getByRole('checkbox')).toBeDisabled()
  await page.getByRole('button', { name: 'Reload preferences' }).click()
  await expect.element(page.getByRole('checkbox', { name: /Payment due Email/ })).not.toBeChecked()
  expect(gateway.save).toHaveBeenCalledWith([{ code: 'due', channel: 'InApp', isEnabled: true }])
  expect(gateway.saveDelivery).not.toHaveBeenCalled()
})

test('reconciles a partial save with authoritative versions and retries only outstanding edits', async () => {
  const items = Array.from({ length: 501 }, (_, index) => ({ ...email, code: String(index) }))
  const restored = items.map((item, index) => ({ ...item, isEnabled: index < 500, version: 35 }))
  gateway.loadDelivery.mockResolvedValueOnce(items).mockResolvedValueOnce(restored).mockResolvedValueOnce(restored)
  gateway.saveDelivery.mockResolvedValueOnce(undefined).mockRejectedValueOnce(new Error('Second batch failed'))
  await render(NgbNotificationPreferencesPage)
  await vi.waitFor(() => expect(document.querySelectorAll('input[type=checkbox]')).toHaveLength(501))
  for (const toggle of document.querySelectorAll<HTMLInputElement>('input[type=checkbox]')) toggle.click()
  const save = page.getByRole('button', { name: 'Save preferences' })
  await save.click()
  await expect.element(page.getByText('Second batch failed')).toBeVisible()
  expect(gateway.saveDelivery.mock.calls[0]?.[0]).toHaveLength(500)
  await page.getByRole('button', { name: 'Reload preferences' }).click()
  await expect.element(save).toBeEnabled()
  await save.click()
  expect(gateway.saveDelivery).toHaveBeenCalledTimes(3)
  expect(gateway.saveDelivery).toHaveBeenLastCalledWith([
    { code: '500', channel: 'Email', isEnabled: true, version: 35 },
  ])
})

test('loads only on sign-in and preserves unsaved edits on a same-account session refresh', async () => {
  gateway.session.getSnapshot.mockReturnValueOnce({ authenticated: false, subject: 'one' })
  gateway.loadDelivery.mockResolvedValue([email])
  await render(NgbNotificationPreferencesPage)
  const notify = gateway.session.subscribe.mock.calls[0]![0]
  expect(gateway.deliveryEnabled).not.toHaveBeenCalled()

  notify({ authenticated: true, subject: 'one' })
  const toggle = page.getByRole('checkbox')
  await toggle.click()
  notify({ authenticated: true, subject: 'one' })
  await expect.element(toggle).toBeChecked()
  expect(gateway.deliveryEnabled).toHaveBeenCalledOnce()

  notify({ authenticated: false, subject: 'one' })
  await expect.element(toggle).not.toBeInTheDocument()
  expect(gateway.deliveryEnabled).toHaveBeenCalledOnce()
  expect(gateway.saveDelivery).not.toHaveBeenCalled()
})

test.each(['discovery', 'rows', 'error'])('ignores late %s while loading another account', async phase => {
  const previous = Promise.withResolvers<unknown>()
  const current = Promise.withResolvers<unknown>()
  if (phase === 'discovery') gateway.deliveryEnabled.mockReturnValueOnce(previous.promise)
  else gateway.loadDelivery.mockReturnValueOnce(previous.promise)
  gateway.loadDelivery.mockReturnValueOnce(current.promise)
  await render(NgbNotificationPreferencesPage)
  const calls = phase === 'discovery' ? 0 : 1
  await vi.waitFor(() => expect(gateway.loadDelivery).toHaveBeenCalledTimes(calls))
  gateway.session.subscribe.mock.calls[0]![0]({ authenticated: true, subject: 'two' })
  await vi.waitFor(() => expect(gateway.loadDelivery).toHaveBeenCalledTimes(calls + 1))

  if (phase === 'error') previous.reject(new Error('Previous account unavailable'))
  else previous.resolve(phase === 'discovery' ? true : [email])
  await expect.element(page.getByText('Loading…')).toBeVisible()
  await expect.element(page.getByText('Previous account unavailable')).not.toBeInTheDocument()
  await expect.element(page.getByRole('checkbox')).not.toBeInTheDocument()

  current.resolve([{ ...email, displayName: 'Second account' }])
  await expect.element(page.getByRole('checkbox', { name: /Second account/ })).toBeEnabled()
  expect(gateway.loadDelivery).toHaveBeenCalledTimes(calls + 1)
})

test('a failed save from the previous account cannot block the current account', async () => {
  const pending = Promise.withResolvers<void>()
  gateway.loadDelivery.mockResolvedValueOnce([email])
    .mockResolvedValueOnce([{ ...email, displayName: 'Second account' }])
  gateway.saveDelivery.mockReturnValueOnce(pending.promise)
  await render(NgbNotificationPreferencesPage)
  await page.getByRole('checkbox').click()
  await page.getByRole('button', { name: 'Save preferences' }).click()
  await expect.element(page.getByRole('button', { name: 'Saving…' })).toBeDisabled()
  gateway.session.subscribe.mock.calls[0]![0]({ authenticated: true, subject: 'two' })
  const current = page.getByRole('checkbox', { name: /Second account/ })
  await expect.element(current).toBeEnabled()

  pending.reject(new Error('Old save failed'))
  await current.click()
  await expect.element(current).toBeChecked()
  await expect.element(page.getByText('Old save failed')).not.toBeInTheDocument()
  await expect.element(page.getByRole('button', { name: 'Save preferences' })).toBeEnabled()
})

test('coalesces reloads and drops an unsaved opt-in when the address becomes unavailable', async () => {
  gateway.loadDelivery.mockResolvedValueOnce([email])
    .mockResolvedValueOnce([{ ...email, unavailableReason: 'missing_email', version: 8 }])
  gateway.saveDelivery.mockRejectedValueOnce(new Error('Profile changed'))
  await render(NgbNotificationPreferencesPage)
  const toggle = page.getByRole('checkbox')
  await toggle.click()
  await page.getByRole('button', { name: 'Save preferences' }).click()
  const reload = page.getByRole('button', { name: 'Reload preferences' })
  await expect.element(reload).toBeEnabled()
  const button = reload.element() as HTMLButtonElement
  button.click()
  button.click()

  await expect.element(page.getByText(/No valid email address/)).toBeVisible()
  await expect.element(toggle).not.toBeChecked()
  await expect.element(toggle).toBeDisabled()
  expect(gateway.loadDelivery).toHaveBeenCalledTimes(2)
  expect(gateway.saveDelivery).toHaveBeenCalledOnce()
})

test('discards results and stops remaining batches when the active account changes', async () => {
  const firstSave = Promise.withResolvers<void>()
  const original = Array.from({ length: 501 }, (_, index) => ({ ...email, code: String(index) }))
  gateway.loadDelivery.mockResolvedValueOnce(original)
    .mockResolvedValueOnce([{ ...email, displayName: 'Second account' }])
  gateway.saveDelivery.mockReturnValueOnce(firstSave.promise)
  await render(NgbNotificationPreferencesPage)
  await vi.waitFor(() => expect(document.querySelectorAll('input[type=checkbox]')).toHaveLength(501))
  for (const toggle of document.querySelectorAll<HTMLInputElement>('input[type=checkbox]')) toggle.click()
  await page.getByRole('button', { name: 'Save preferences' }).click()
  await vi.waitFor(() => expect(gateway.saveDelivery).toHaveBeenCalledOnce())
  gateway.session.subscribe.mock.calls[0]![0]({ subject: 'two', authenticated: true })
  firstSave.resolve()
  await expect.element(page.getByRole('checkbox', { name: /Second account/ })).toBeVisible()
  expect(gateway.saveDelivery).toHaveBeenCalledOnce()
  expect(gateway.loadDelivery).toHaveBeenCalledTimes(2)
})
