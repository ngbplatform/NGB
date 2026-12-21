import assert from 'node:assert/strict'
import { readdir, readFile } from 'node:fs/promises'
import { setTimeout as delay } from 'node:timers/promises'
import { domainTargets, renderQuery, verifyDomainFilters, verifyTraffic } from './grafana-traffic.mjs'

export async function checkGrafana(args, { get = fetch, pause = delay, log = console.log } = {}) {
  const port = Number(args[0])
  const provisioningOnly = args[1] === '--provisioning-only'
  const requireBoth = args[1] === '--require-domain-filters'
  assert.equal(args.length, provisioningOnly || requireBoth ? 2 : 1,
    'Usage: check-grafana.mjs PORT [--provisioning-only | --require-domain-filters]')
  assert.ok([3001, 3002, 3003, 3004, 5190].includes(port), 'Pass the local Grafana port.')
  const origin = 'http://127.0.0.1:' + port

  async function request(path) {
    const response = await get(origin + path, { signal: AbortSignal.timeout(10000), redirect: 'error' })
    assert.ok(response.ok, `Unexpected Grafana status ${response.status} for ${path}`)
    return response.json()
  }

  const directory = new URL('../../docker/grafana/dashboards/', import.meta.url)
  const dashboards = await Promise.all((await readdir(directory)).filter(name => name.endsWith('.json'))
    .map(async name => JSON.parse(await readFile(new URL(name, directory), 'utf8'))))
  assert.equal(dashboards.length, 6)

  for (let attempt = 1; ; attempt++) {
    try {
      const found = await request('/api/search?type=dash-db')
      const ready = dashboards.every(item =>
        found.some(entry => entry.uid === item.uid && entry.folderTitle === 'NGB Platform'))
      assert.ok(ready, 'Missing dashboard in NGB Platform')
      break
    } catch (error) {
      if (attempt === 30) throw error
      await pause(2000)
    }
  }

  const home = await request('/api/dashboards/home')
  assert.ok(home.dashboard?.title === 'NGB Platform Overview' || home.redirectUri?.endsWith('/ngb-platform-overview'))
  for (const uid of ['prometheus', 'tempo']) {
    assert.equal((await request('/api/datasources/uid/' + uid)).uid, uid)
  }

  const end = Math.floor(Date.now() / 1000)

  async function prometheus(query, seconds) {
    const params = new URLSearchParams({ start: end - seconds, end, step: '30', query })
    const response = await request('/api/datasources/proxy/uid/prometheus/api/v1/query_range?' + params)
    assert.equal(response.status, 'success')
    return response.data.result
  }

  let queries = 0
  let populated = 0
  let overview
  const targets = []
  for (const item of dashboards) {
    const { dashboard, meta } = await request('/api/dashboards/uid/' + item.uid)
    assert.equal(meta.folderTitle, 'NGB Platform')
    assert.equal(dashboard.title, item.title)
    if (item.uid === 'ngb-platform-overview') overview = dashboard
    else targets.push(...domainTargets(dashboard))
    for (const panel of dashboard.panels.flatMap(panel => panel.panels ?? [panel])) {
      for (const target of panel.targets) {
        const trace = target.datasource.uid === 'tempo'
        const query = renderQuery(target.expr ?? target.query)
        let result
        if (trace) {
          const params = new URLSearchParams({ start: end - 3600, end, q: query, limit: '20' })
          result = (await request('/api/datasources/proxy/uid/tempo/api/search?' + params)).traces
        } else {
          result = await prometheus(query, 3600)
        }
        if (result.length) populated++
        queries++
      }
    }
    log(`Verified ${dashboard.title}`)
  }

  log(`${queries} queries accepted, ${populated} returned data.`)
  if (provisioningOnly) {
    log('Provisioning only. Traffic and filter validation skipped.')
  } else {
    await verifyTraffic(overview, query => prometheus(query, 300))
    const verified = await verifyDomainFilters(targets, query => prometheus(query, 300), requireBoth)
    log(`Verified ${verified.document} document and ${verified.operation} operation queries out of ${targets.length} with recent traffic.`)
    log('Verified runtime working set, HTTP rate and P95 with positive and negative filters over five minutes.')
  }
}
