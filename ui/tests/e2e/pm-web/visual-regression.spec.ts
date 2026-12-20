import { expect, test } from '@playwright/test'

import { receivablePaymentBaseDocumentsFixture } from '../fixtures/pmMetadataRoutes'
import {
  mockCommandPaletteApis,
  mockGenericMetadataCatalogApis,
  mockGenericMetadataDocumentApis,
  mockHomeDashboardApis,
  mockWorkCenterApis,
  rejectUnhandledApiRequests,
} from '../support/mockApi'
import { PM_TEST_IDS, PM_TEST_ROUTES } from '../support/routes'

const existingPaymentPath = `/documents/pm.receivable_payment/${PM_TEST_IDS.receivablePaymentDocumentId}`

test.describe('pm-web visual regression', () => {
  test('captures the home desktop shell', async ({ page }) => {
    await mockHomeDashboardApis(page)
    await rejectUnhandledApiRequests(page, [
      '/api/main-menu',
      '/api/dashboard',
      '/api/reports/pm.occupancy.summary/execute',
      '/api/reports/pm.maintenance.queue/execute',
      '/api/documents/pm.lease',
      '/api/documents/pm.rent_charge',
      '/api/documents/pm.receivable_charge',
      '/api/documents/pm.late_fee_charge',
      '/api/documents/pm.receivable_payment',
      '/api/documents/pm.receivable_returned_payment',
      '/api/receivables/reconciliation',
      '/api/accounting/period-closing/calendar',
    ])

    await page.goto(PM_TEST_ROUTES.home)
    await expect(page.getByTestId('site-shell')).toBeVisible()
    await expect(page.getByRole('button', { name: 'AI Assistant', exact: true })).toHaveCount(0)
    await expect(page.getByTestId('site-shell')).toHaveScreenshot('home-shell-desktop.png', {
      animations: 'disabled',
      caret: 'hide',
    })
  })

  test('captures the desktop command palette dialog', async ({ page }) => {
    await mockHomeDashboardApis(page)
    await mockCommandPaletteApis(page)
    await rejectUnhandledApiRequests(page, [
      '/api/main-menu',
      '/api/dashboard',
      '/api/report-definitions',
      '/api/search/command-palette',
      '/api/reports/pm.occupancy.summary/execute',
      '/api/reports/pm.maintenance.queue/execute',
      '/api/documents/pm.lease',
      '/api/documents/pm.rent_charge',
      '/api/documents/pm.receivable_charge',
      '/api/documents/pm.late_fee_charge',
      '/api/documents/pm.receivable_payment',
      '/api/documents/pm.receivable_returned_payment',
      '/api/receivables/reconciliation',
      '/api/accounting/period-closing/calendar',
    ])

    await page.goto(PM_TEST_ROUTES.home)
    await page.getByRole('button', { name: /Search pages, records, reports, or run a command/i }).click()

    const dialog = page.getByTestId('command-palette-dialog')
    const search = page.waitForResponse('**/api/search/command-palette')
    await page.getByTestId('command-palette-input').fill('payables')
    expect((await search).ok()).toBe(true)
    await expect(dialog.getByText('Updating remote results…')).toHaveCount(0)
    await expect(dialog.getByRole('option', { name: /Payables/ })).toBeVisible()

    await expect(dialog).toHaveScreenshot('command-palette-dialog-desktop.png', {
      animations: 'disabled',
      caret: 'hide',
    })
  })

  test('captures the empty generic party register state', async ({ page }) => {
    await mockGenericMetadataCatalogApis(page, { initialItems: [] })
    await rejectUnhandledApiRequests(page, [
      '/api/main-menu',
      '/api/catalogs/pm.party',
    ])

    await page.goto(PM_TEST_ROUTES.genericPartyCatalog)

    await expect(page.getByRole('button', { name: 'AI Assistant', exact: true })).toHaveCount(0)
    await expect(page.getByTestId('site-shell')).toHaveScreenshot('party-catalog-empty-desktop.png', {
      animations: 'disabled',
      caret: 'hide',
    })
  })

  test('captures the posted receivable payment read-only state', async ({ page }) => {
    const postedDocuments = receivablePaymentBaseDocumentsFixture.map((document, index) =>
      index === 0 ? { ...document, status: 2 } : { ...document })

    await mockGenericMetadataDocumentApis(page, { initialDocuments: postedDocuments })
    await rejectUnhandledApiRequests(page, [
      '/api/main-menu',
      '/api/documents/pm.receivable_payment',
      '/api/audit/entities',
    ])

    await page.goto(existingPaymentPath)

    const main = page.getByTestId('site-main')
    await expect(main.getByRole('heading', { name: 'Receivable Payment RP-2026-0007', exact: true })).toBeVisible()
    await expect(main.getByRole('button', { name: 'Save', exact: true })).toBeDisabled()
    await expect(main.getByRole('button', { name: 'Attachments (0)', exact: true })).toHaveCount(0)
    await expect(main.getByRole('button', { name: 'Notes (0)', exact: true })).toHaveCount(0)

    await expect(main).toHaveScreenshot('receivable-payment-posted-readonly-desktop.png', {
      animations: 'disabled',
      caret: 'hide',
    })

    await main.getByRole('button', { name: 'More actions', exact: true }).click()
    await expect(page.getByRole('menuitem', { name: 'Attachments (0)', exact: true })).toBeEnabled()
    await expect(page.getByRole('menuitem', { name: 'Notes (0)', exact: true })).toBeEnabled()
  })

  test('captures the Work Center drawer and full workspace', async ({ page }) => {
    await mockWorkCenterApis(page)
    await rejectUnhandledApiRequests(page, ['/api/main-menu'])

    await page.goto(PM_TEST_ROUTES.home)
    await page.getByRole('button', { name: 'Work Center' }).click()

    const drawer = page.getByTestId('drawer-panel')
    await expect(drawer).toBeVisible()
    await expect(drawer).toHaveScreenshot('work-center-drawer-desktop.png', {
      animations: 'disabled',
      caret: 'hide',
    })

    await drawer.getByRole('button', { name: 'View all', exact: true }).click()
    await expect(page).toHaveURL(/\/work-center\?tab=attention$/)
    await expect(page.getByTestId('site-main')).toHaveScreenshot('work-center-page-desktop.png', {
      animations: 'disabled',
      caret: 'hide',
    })
  })
})
