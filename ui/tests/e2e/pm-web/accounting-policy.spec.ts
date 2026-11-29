import { expect, test } from '@playwright/test'

import { expectNoHorizontalPageOverflow } from '../support/assertions'
import { mockAccountingPolicyApis, rejectUnhandledApiRequests } from '../support/mockApi'
import { PM_TEST_ROUTES } from '../support/routes'

test.describe('pm-web accounting policy mobile layout', () => {
  test('accounting policy settings stay within the mobile viewport', async ({ page }) => {
    await mockAccountingPolicyApis(page)
    await rejectUnhandledApiRequests(page, [
      '/api/main-menu',
      '/api/catalogs/pm.accounting_policy',
    ])

    await page.goto(PM_TEST_ROUTES.accountingPolicy)

    const settingsPage = page.getByTestId('accounting-policy-page')
    const settingsForm = page.getByTestId('accounting-policy-form')
    const fieldLabels = settingsForm.locator('label[for]')

    await expect(settingsPage).toBeVisible()
    await expect(settingsPage.getByText('Accounting Policy', { exact: true })).toBeVisible()
    await expect(settingsForm).toBeVisible()

    for (const name of [
      'Default Cash Control Account',
      'Tenant Receivables (A/R) Account',
      'Vendor Payables (A/P) Account',
    ]) {
      await expect(fieldLabels.and(settingsForm.getByText(name, { exact: true }))).toBeVisible()
      await expect(settingsForm.getByRole('combobox', { name, exact: true })).toBeVisible()
    }

    await expectNoHorizontalPageOverflow(page)
  })
})
