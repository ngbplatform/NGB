import assert from 'node:assert/strict'
import { readdir, readFile } from 'node:fs/promises'
import { setTimeout as delay } from 'node:timers/promises'
import { parseEnv } from 'node:util'
import { domainTargets, renderQuery, verifyDomainFilters, verifyTraffic } from './grafana-traffic.mjs'

const demos = new Map([[3001, 'trade'], [3002, 'pm'], [3003, 'ab'], [3004, 'crm']])

class GrafanaAccessError extends Error {}

async function credentials(port, env) {
  const stack = demos.get(port)
  const defaults = stack && !env.GRAFANA_DEFAULT_ADMIN_PASSWORD
    ? parseEnv(await readFile(new URL('../../.env.' + stack, import.meta.url), 'utf8'))
    : {}
  const user = env.GRAFANA_DEFAULT_ADMIN_NAME ?? defaults.GRAFANA_DEFAULT_ADMIN_NAME ?? 'admin'
  const password = env.GRAFANA_DEFAULT_ADMIN_PASSWORD ?? defaults.GRAFANA_DEFAULT_ADMIN_PASSWORD
  assert.ok(password, 'Supply GRAFANA_DEFAULT_ADMIN_PASSWORD from the private environment.')
  return { Authorization: 'Basic ' + Buffer.from(user + ':' + password).toString('base64') }
}

async function checkLogLinks(request) {
  const tempo = await request('/api/datasources/uid/tempo')
  const loki = await request('/api/datasources/uid/loki')
  assert.equal(tempo.uid, 'tempo')
  assert.equal(loki.uid, 'loki')
  const links = tempo.jsonData.tracesToLogsV2
  assert.equal(links.datasourceUid, 'loki')
  assert.equal(links.customQuery, true)
  assert.ok(links.tags.some(tag => tag.key === 'service.name' && tag.value === 'service_name'))
  assert.ok(links.query.includes('trace_id = "${__trace.traceId}"'))
  assert.ok(loki.jsonData.derivedFields.some(field => field.datasourceUid === 'tempo' &&
    field.matcherType === 'label' && field.matcherRegex === 'trace_id' && field.url === '${__value.raw}'))
}

export async function checkGrafana(args, { get = fetch, pause = delay, log = console.log, env = process.env } = {}) {
  const port = Number(args[0])
  const provisioningOnly = args[1] === '--provisioning-only'
  const requireBoth = args[1] === '--require-domain-filters'
  assert.equal(args.length, provisioningOnly || requireBoth ? 2 : 1,
    'Usage: check-grafana.mjs PORT [--provisioning-only | --require-domain-filters]')
  assert.ok(demos.has(port) || port === 5190, 'Pass the local Grafana port.')
  const origin = 'http://127.0.0.1:' + port
  const headers = await credentials(port, env)

  function fetchLocal(path, headers) {
    return get(origin + path, { headers, signal: AbortSignal.timeout(10000), redirect: 'error' })
  }

  async function request(path) {
    const response = await fetchLocal(path, headers)
    if (response.status === 401 || response.status === 403) {
      throw new GrafanaAccessError('Grafana rejected credentials. Check the admin account on the existing volume.')
    }
    assert.ok(response.ok, `Unexpected Grafana status ${response.status} for ${path}`)
    return response.json()
  }

  const directory = new URL('../../docker/grafana/dashboards/', import.meta.url)
  const dashboards = await Promise.all((await readdir(directory)).filter(name => name.endsWith('.json'))
    .map(async name => JSON.parse(await readFile(new URL(name, directory), 'utf8'))))
  assert.equal(dashboards.length, 6)

  const search = '/api/search?type=dash-db'
  for (let attempt = 1; ; attempt++) {
    try {
      const anonymous = await fetchLocal(search, {})
      if (anonymous.ok) throw new GrafanaAccessError('Grafana must reject anonymous dashboard access.')
      assert.equal(anonymous.status, 401)
      const found = await request(search)
      const ready = dashboards.every(item =>
        found.some(entry => entry.uid === item.uid && entry.folderTitle === 'NGB Platform'))
      assert.ok(ready, 'Missing dashboard in NGB Platform')
      break
    } catch (error) {
      if (attempt === 30 || error instanceof GrafanaAccessError) throw error
      await pause(2000)
    }
  }

  const home = await request('/api/dashboards/home')
  assert.ok(home.dashboard?.title === 'NGB Platform Overview' || home.redirectUri?.endsWith('/ngb-platform-overview'))
  assert.equal((await request('/api/datasources/uid/prometheus')).uid, 'prometheus')
  await checkLogLinks(request)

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
          const params = new URLSearchParams({ start: end - 3600, end, q: query, limit: target.limit })
          result = (await request('/api/datasources/proxy/uid/tempo/api/search?' + params)).traces
        } else if (target.instant) {
          const params = new URLSearchParams({ time: end, query })
          const response = await request('/api/datasources/proxy/uid/prometheus/api/v1/query?' + params)
          assert.equal(response.status, 'success')
          result = response.data.result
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
