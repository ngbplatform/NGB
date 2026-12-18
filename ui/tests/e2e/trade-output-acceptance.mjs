import assert from 'node:assert/strict'
import { mkdir, mkdtemp, readFile, writeFile } from 'node:fs/promises'
import { join, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'
import { expect, chromium } from '@playwright/test'
import { unzipSync, strFromU8 } from 'fflate'
import { createServer } from 'vite'

const ui = fileURLToPath(new URL('../../', import.meta.url))
const root = join(ui, 'ngb-trade-web')
const chunks = []
for await (const chunk of process.stdin) chunks.push(chunk)
const { origin, token, date } = JSON.parse(Buffer.concat(chunks).toString('utf8'))
assert.equal(new URL(origin).hostname, '127.0.0.1')
const evidence = resolve(ui, '../artifacts/verification/trade-output')
await mkdir(evidence, { recursive: true })
const output = await mkdtemp(join(evidence, 'run-'))
const server = await createServer({
  root, mode: 'e2e', configFile: join(root, 'vite.config.ts'), logLevel: 'warn',
  server: {
    host: '127.0.0.1', port: 0,
    proxy: {
      '/api/': {
        target: origin,
        configure(proxy) {
          proxy.on('proxyReq', request => request.setHeader('Authorization', 'Bearer ' + token))
        },
      },
    },
  },
})
let browser
try {
  await server.listen()
  const baseURL = 'http://127.0.0.1:' + server.httpServer.address().port
  browser = await chromium.launch()
  const context = await browser.newContext({ baseURL, acceptDownloads: true })
  await context.addInitScript(() => {
    window.__NGB_RUNTIME_CONFIG__ = {
      VITE_API_BASE_URL: location.origin, VITE_NGB_E2E_AUTH_BYPASS: 'true',
      VITE_KEYCLOAK_URL: location.origin, VITE_KEYCLOAK_REALM: 'ngb', VITE_KEYCLOAK_CLIENT_ID: 'ngb',
    }
    window.print = () => { window.printRequests = (window.printRequests ?? 0) + 1 }
    Object.defineProperty(window, 'showSaveFilePicker', { configurable: true, value: undefined })
  })
  const page = await context.newPage()
  page.setDefaultTimeout(12_000)
  const documents = [
    ['sales_invoice', 'Northwind replenishment', 'Alpha Widget'],
    ['purchase_receipt', 'Initial stock from Acme Supply', 'Bravo Gadget'],
    ['customer_return', 'Northwind partial return', 'Alpha Widget'],
    ['inventory_transfer', 'Rebalance fast movers', 'Charlie Cable'],
    ['customer_payment', 'Northwind payment', 'Northwind Retail'],
    ['vendor_payment', 'Acme settlement', 'Acme Supply'],
  ]
  const ids = new Map()
  for (const [code, notes, label] of documents) {
    const type = 'trd.' + code
    const response = await context.request.get('/api/documents/' + type + '?limit=10')
    assert.equal(response.status(), 200)
    const record = (await response.json()).items.find(item => item.payload.fields.notes === notes)
    assert.ok(record, notes)
    ids.set(code, record)
    await page.goto('/documents/' + type + '/' + record.id)
    await page.getByRole('button', { name: 'More actions' }).click()
    await page.getByRole('menuitem', { name: 'Print', exact: true }).click()
    await expect(page).toHaveURL(/\/print\?/)
    const printable = page.locator('.document-print-sheet')
    await expect(printable).toContainText(notes)
    await expect(printable).toContainText(label)
    await expect(printable).toContainText(record.number)
    assert.equal(await page.locator('.template-sheet').count(), code === 'vendor_payment' ? 0 : 1)
    await expect.poll(() => page.evaluate(() => window.printRequests)).toBe(1)
    await page.pdf({ path: join(output, code + '.pdf'), preferCSSPageSize: true, printBackground: true })
  }

  const records = await context.request.get('/api/documents/trd.sales_invoice?limit=10')
  const longInvoice = (await records.json()).items.find(record => record.payload.fields.notes === 'Multipage print acceptance')
  await page.goto('/documents/trd.sales_invoice/' + longInvoice.id + '/print')
  await expect(page.locator('table').filter({ has: page.locator('th') }).locator('tbody tr')).toHaveCount(120)
  await page.pdf({ path: join(output, 'multipage-invoice.pdf'), preferCSSPageSize: true, printBackground: true })

  const invoice = ids.get('sales_invoice')
  await page.goto('/documents/trd.sales_invoice/' + invoice.id)
  await page.getByRole('button', { name: 'More actions' }).click()
  await page.getByRole('menuitem', { name: 'Where used' }).click()
  const drawer = page.getByTestId('drawer-panel')
  await expect(drawer.locator('li')).toHaveCount(2)
  await expect(drawer.getByTestId('drawer-header')).toContainText(invoice.display)
  await expect(drawer.getByText('Total: 2')).toBeVisible()
  const returns = drawer.getByRole('button', { name: 'Customer Returns (1)' })
  await returns.click()
  await expect(returns).toHaveAttribute('aria-expanded', 'false')
  await expect(drawer.locator('li')).toHaveCount(1)
  await returns.click()
  await drawer.screenshot({ path: join(output, 'where-used.png') })
  const payment = ids.get('customer_payment')
  await drawer.getByRole('searchbox').fill(payment.number)
  await expect(drawer.locator('li')).toHaveCount(1)
  await expect(drawer.getByText('Total: 1')).toBeVisible()
  await expect(drawer.getByText('Customer Payments (1)')).toBeVisible()
  await expect(drawer.locator('li')).not.toContainText('Related Sales Invoice')
  await drawer.locator('li button').click()
  await expect(page).toHaveURL(new RegExp(payment.id))
  await page.goBack()
  await expect(page).toHaveURL(new RegExp(invoice.id))

  const warehouseResponse = await context.request.get('/api/catalogs/trd.warehouse/' + invoice.payload.fields.warehouse_id.id)
  assert.equal(warehouseResponse.status(), 200)
  const warehouse = await warehouseResponse.json()
  assert.ok(warehouse.display.includes('Main Warehouse'))
  await page.goto('/catalogs/trd.warehouse/' + warehouse.id)
  await page.getByRole('button', { name: 'More actions' }).click()
  await page.getByRole('menuitem', { name: 'Where used' }).click()
  await expect(drawer.getByTestId('drawer-header')).toContainText(warehouse.display)
  await expect(drawer.getByRole('button', { name: /^Inventory Transfers \(/ })).toBeVisible()
  await expect(drawer.getByText('Posted', { exact: true }).first()).toBeVisible()
  await drawer.screenshot({ path: join(output, 'where-used-warehouse.png') })

  for (const [code, heading, label, value] of [
    ['inventory_balances', 'Inventory Balances', 'Alpha Widget', 33],
    ['current_item_prices', 'Current Item Prices', 'Alpha Widget', 10],
    ['sales_by_customer', 'Sales by Customer', 'Northwind Retail', 150],
  ]) {
    const reportCode = 'trd.' + code
    const parameters = code === 'sales_by_customer' ? { from_utc: date.slice(0, 8) + '01', to_utc: date }
      : code === 'inventory_balances' ? { as_of_utc: date } : {}
    const layout = code === 'inventory_balances' ? {
      rowGroups: [{ fieldCode: 'item_display' }], measures: [{ measureCode: 'quantity_on_hand' }],
      showDetails: false, showGrandTotals: true, showSubtotals: false,
    } : undefined
    const ctx = Buffer.from(JSON.stringify({ reportCode, request: { parameters, layout } })).toString('base64url')
    await page.goto('/reports/' + reportCode + '?ctx=' + ctx)
    const downloaded = page.waitForEvent('download')
    await page.getByTitle('Download', { exact: true }).click()
    const file = await downloaded
    const path = join(output, code + '.xlsx')
    await file.saveAs(path)
    const zip = unzipSync(await readFile(path))
    const sheet = strFromU8(zip['xl/worksheets/sheet1.xml'])
    const values = await page.evaluate(({ sheet, label }) => {
      const document = new DOMParser().parseFromString(sheet, 'application/xml')
      const rows = [...document.getElementsByTagNameNS('*', 'row')]
      const selected = rows.filter(row => [...row.getElementsByTagNameNS('*', 't')].some(text => text.textContent === label))
      return {
        title: rows[0].textContent,
        numbers: selected.flatMap(row => [...row.getElementsByTagNameNS('*', 'v')].map(v => Number(v.textContent))),
      }
    }, { sheet, label })
    assert.equal(values.title.trim(), heading)
    assert.ok(values.numbers.includes(value), code + ' expected ' + value + ' for ' + label)
    if (code === 'inventory_balances') {
      assert.ok(sheet.includes('As of: ' + date))
      assert.ok(!sheet.includes('>Warehouse<'))
      assert.ok(sheet.includes('>Item<') && sheet.includes('>Quantity On Hand<'))
    }
  }
  await writeFile(join(output, 'result.json'), JSON.stringify({ date, documents: 5, universalDocuments: 1, reports: 3, multiPageRows: 120, whereUsed: true }, null, 2) + '\n')
  console.log('Trade browser acceptance passed. Evidence in ' + output)
} finally {
  await browser?.close()
  await server.close()
}
