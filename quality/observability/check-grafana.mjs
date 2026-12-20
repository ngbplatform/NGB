import assert from 'node:assert/strict'
import { readdir, readFile } from 'node:fs/promises'
import { setTimeout as delay } from 'node:timers/promises'

const port = Number(process.argv[2])
assert.ok([3001, 3002, 3003, 3004, 5190].includes(port), 'Pass the local Grafana port.')
const origin = 'http://127.0.0.1:' + port

async function request(path) {
  const response = await fetch(origin + path, { signal: AbortSignal.timeout(10000), redirect: 'error' })
  assert.ok(response.ok, `Unexpected Grafana status ${response.status} for ${path}`)
  return response.json()
}

const directory = new URL('../../docker/grafana/dashboards/', import.meta.url)
const dashboards = await Promise.all((await readdir(directory)).filter(name => name.endsWith('.json'))
  .map(async name => JSON.parse(await readFile(new URL(name, directory), 'utf8'))))
assert.equal(dashboards.length, 6)

for (let attempt = 0; attempt < 30; attempt++) {
  try {
    const found = await request('/api/search?type=dash-db')
    if (dashboards.every(item => found.some(entry => entry.uid === item.uid && entry.folderTitle === 'NGB Platform'))) break
  } catch (error) {
    if (attempt === 29) throw error
  }
  await delay(2000)
}

const home = await request('/api/dashboards/home')
assert.ok(home.dashboard?.title === 'NGB Platform Overview' || home.redirectUri?.endsWith('/ngb-platform-overview'))
for (const uid of ['prometheus', 'tempo']) {
  assert.equal((await request('/api/datasources/uid/' + uid)).uid, uid)
}

const end = Math.floor(Date.now() / 1000)
let queries = 0
let populated = 0
for (const item of dashboards) {
  const { dashboard, meta } = await request('/api/dashboards/uid/' + item.uid)
  assert.equal(meta.folderTitle, 'NGB Platform')
  assert.equal(dashboard.title, item.title)
  for (const panel of dashboard.panels.flatMap(panel => panel.panels ?? [panel])) {
    for (const target of panel.targets) {
      const trace = target.datasource.uid === 'tempo'
      const query = (target.expr ?? target.query).replaceAll('$__rate_interval', '2m')
        .replace(/\$(service|environment|instance|operation|document)\b/g, '.*')
      assert.ok(!query.includes('$'), 'Unresolved dashboard filter')
      const params = new URLSearchParams({ start: end - 3600, end })
      let result
      if (trace) {
        params.set('q', query)
        params.set('limit', '20')
        result = (await request('/api/datasources/proxy/uid/tempo/api/search?' + params)).traces
      } else {
        params.set('query', query)
        params.set('step', '30')
        const response = await request('/api/datasources/proxy/uid/prometheus/api/v1/query_range?' + params)
        assert.equal(response.status, 'success')
        result = response.data.result
      }
      if (result?.length) populated++
      queries++
    }
  }
  console.log(`Verified ${dashboard.title}`)
}

console.log(`${queries} queries accepted, ${populated} returned data.`)
