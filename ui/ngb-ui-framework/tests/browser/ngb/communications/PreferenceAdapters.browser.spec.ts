import { createPinia } from 'pinia'
import { page } from 'vitest/browser'
import { beforeEach, expect, test, vi } from 'vitest'
import { render } from 'vitest-browser-vue'
import { getFeatures } from '../../../../src/ngb/features/api'
import { configureNgbWorkCenter, type NgbWorkCenterConfig } from '../../../../src/ngb/work-center/config'
import { createDefaultNgbWorkCenterConfig } from '../../../../src/ngb/work-center/defaultConfig'
import NgbNotificationPreferencesPage from '../../../../src/ngb/work-center/NgbNotificationPreferencesPage.vue'

vi.mock('../../../../src/ngb/features/api', () => ({ getFeatures: vi.fn() }))

const gateway = {
  getSummary: vi.fn(),
  getItems: vi.fn(),
  markNotificationRead: vi.fn(),
  dismissNotification: vi.fn(),
  markTaskRead: vi.fn(),
  claimTask: vi.fn(),
  snoozeTask: vi.fn(),
  getPreferences: vi.fn(),
  updatePreferences: vi.fn(),
  getDeliveryPreferences: vi.fn(),
  updateDeliveryPreferences: vi.fn(),
}

const config: NgbWorkCenterConfig = {
  gateway,
  session: {
    getSnapshot: () => ({ authenticated: true, subject: 'user' }),
    getAccessToken: vi.fn(),
    subscribe: () => () => {},
  },
  createRealtimeClient: vi.fn(),
}

const email = {
  category: 'Messages',
  code: 'notification',
  displayName: 'New notification',
  isEnabled: false,
  userCanDisable: true,
  isMandatory: false,
  channel: 'Email',
  kind: 'Notification',
  version: 1,
}

beforeEach(() => {
  vi.resetAllMocks()
  gateway.getDeliveryPreferences.mockResolvedValue([email])
})

test('a standalone delivery gateway can render and save without Pinia or platform discovery', async () => {
  configureNgbWorkCenter(config)
  await render(NgbNotificationPreferencesPage)
  await page.getByRole('checkbox', { name: /New notification Email/ }).click()
  await page.getByRole('button', { name: 'Save preferences' }).click()
  expect(gateway.updateDeliveryPreferences).toHaveBeenCalledWith([
    { code: email.code, channel: 'Email', isEnabled: true, version: 1 },
  ])
  expect(getFeatures).not.toHaveBeenCalled()
  expect(gateway.getPreferences).not.toHaveBeenCalled()
})

test('the default adapter distinguishes discovery failure from an explicitly disabled deployment', async () => {
  configureNgbWorkCenter({
    ...config,
    deliveryPreferencesEnabled: createDefaultNgbWorkCenterConfig().deliveryPreferencesEnabled,
  })
  vi.mocked(getFeatures).mockRejectedValueOnce(new Error('Discovery unavailable')).mockResolvedValueOnce([])
  gateway.getPreferences.mockResolvedValueOnce([{ ...email, channel: 'InApp' }])

  await render(NgbNotificationPreferencesPage, { global: { plugins: [createPinia()] } })
  await expect.element(page.getByText(/Discovery unavailable/)).toBeVisible()
  expect(gateway.getPreferences).not.toHaveBeenCalled()
  expect(gateway.getDeliveryPreferences).not.toHaveBeenCalled()

  await page.getByRole('button', { name: 'Reload preferences' }).click()
  await expect.element(page.getByRole('checkbox', { name: /New notification/ })).toBeEnabled()
  expect(gateway.getPreferences).toHaveBeenCalledOnce()
  expect(gateway.getDeliveryPreferences).not.toHaveBeenCalled()
})
