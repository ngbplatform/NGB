import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { resolve, sep } from 'node:path'
import { fileURLToPath } from 'node:url'

const root = fileURLToPath(new URL('../../../../', import.meta.url))
const { chromium } = createRequire(resolve(root, 'ui/package.json'))('playwright')
const web = resolve(root, 'artifacts/communications/baseline/web')
const origin = 'https://localhost'
const api = process.env.NGB_TEST_API
const keycloak = process.env.NGB_TEST_KEYCLOAK
assert.match(api, /^http:\/\/(localhost|127\.0\.0\.1):\d+$/)
assert.match(keycloak, /^http:\/\/(localhost|127\.0\.0\.1):\d+\/?$/)
const configuration = {
  VITE_API_BASE_URL: '',
  VITE_KEYCLOAK_URL: keycloak,
  VITE_KEYCLOAK_REALM: process.env.NGB_TEST_REALM,
  VITE_KEYCLOAK_CLIENT_ID: process.env.NGB_TEST_CLIENT,
}

const browser = await chromium.launch()
try {
  const page = await browser.newPage()
  let externalCalls = 0
  await page.route(origin + '/**', async route => {
    const request = route.request()
    const { pathname, search } = new URL(request.url())
    if (pathname.startsWith('/api/') || pathname.startsWith('/hubs/')) {
      if (pathname.endsWith('/delivery-preferences')) externalCalls++
      const response = await route.fetch({ url: api + pathname + search, maxRedirects: 0 })
      return route.fulfill({ response })
    }
    if (pathname === '/runtime-config.js') {
      return route.fulfill({
        contentType: 'application/javascript',
        body: 'window.__NGB_RUNTIME_CONFIG__ = ' + JSON.stringify(configuration),
      })
    }
    const asset = pathname.startsWith('/assets/') || pathname === '/silent-check-sso.html' || pathname === '/favicon.svg'
    const path = resolve(web, asset ? pathname.slice(1) : 'index.html')
    assert.ok(path.startsWith(web + sep))
    return route.fulfill({ path })
  })
  // Playwright routes only the first URL in a redirect chain. Start a new navigation
  // for the callback so that Chromium receives the archived app from the fixture.
  await page.route(new URL('/realms/**/login-actions/**', keycloak).href, async route => {
    const response = await route.fetch({ maxRedirects: 0 })
    if (response.status() !== 302 && response.status() !== 303) return route.fulfill({ response })
    const callback = new URL(response.headers().location)
    assert.equal(callback.origin, origin)
    const location = JSON.stringify(callback.href).replaceAll('<', '%3C')
    await route.fulfill({ contentType: 'text/html', body: '<script>location.replace(' + location + ')</script>' })
  })
  await page.route(new URL('/realms/**/protocol/openid-connect/token', keycloak).href, async route => {
    const response = await route.fetch({ maxRedirects: 0 })
    await route.fulfill({ response })
  })
  await page.goto(origin + '/settings/notifications')
  await page.locator('#username').waitFor()
  assert.equal(new URL(page.url()).origin, new URL(keycloak).origin)
  await page.locator('#username').fill(process.env.NGB_TEST_USERNAME)
  await page.locator('#password').fill(process.env.NGB_TEST_PASSWORD)
  await page.locator('#kc-login').click()
  const checkbox = page.getByRole('checkbox', { name: /^Payment / })
  await checkbox.waitFor()
  assert.equal(await checkbox.isChecked(), true)
  await checkbox.uncheck()
  const refreshed = page.waitForResponse(response =>
    response.request().method() === 'GET' && response.url().endsWith('/api/me/notification-preferences'))
  const submitted = page.waitForResponse(response =>
    response.request().method() === 'PUT' && response.url().endsWith('/api/me/notification-preferences'))
  await page.getByRole('button', { name: 'Save preferences' }).click()
  const response = await submitted
  assert.equal(response.status(), 204)
  const updates = response.request().postDataJSON().preferences
  assert.ok(updates.every(item => item.channel === 'InApp'))
  assert.ok(updates.some(item => item.code === 'pm.test_email' && !item.isEnabled))
  assert.equal((await refreshed).status(), 200)
  assert.equal(externalCalls, 0)
  console.log('Legacy browser saved InApp preferences only.')
} finally {
  for (const context of browser.contexts()) {
    for (const page of context.pages()) await page.unrouteAll({ behavior: 'wait' })
  }
  await browser.close()
}
