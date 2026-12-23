import assert from 'node:assert/strict'
import { readdir, readFile } from 'node:fs/promises'
import test from 'node:test'
import { checkGrafana } from './grafana-checks.mjs'
import { domainTargets, renderQuery, verifyDomainFilters, verifyTraffic } from './grafana-traffic.mjs'

const directory = new URL('../../docker/grafana/dashboards/', import.meta.url)
const dashboards = await Promise.all((await readdir(directory)).filter(name => name.endsWith('.json'))
  .map(async name => JSON.parse(await readFile(new URL(name, directory), 'utf8'))))
const overview = dashboards.find(item => item.uid === 'ngb-platform-overview')
const documents = dashboards.find(item => item.uid === 'ngb-documents-and-catalogs')
const metric = {
  service_name: 'NGB.Smoke+API',
  deployment_environment_name: 'Dev.Test',
  service_instance_id: 'local(1)'
}
const samples = [{ metric, values: [[1, '2']] }]

function fixture({ active = true, ready = true, domain = false } = {}) {
  const messages = []
  const queries = []
  let retries = 0

  function respond({ pathname, searchParams }) {
    if (pathname === '/api/search') {
      return ready ? dashboards.map(item => ({ uid: item.uid, folderTitle: 'NGB Platform' })) : []
    }
    if (pathname === '/api/dashboards/home') {
      return active ? { dashboard: overview } : { redirectUri: '/d/ngb-platform-overview' }
    }
    const uid = pathname.split('/').at(-1)
    if (uid === 'tempo') {
      return {
        uid,
        jsonData: {
          tracesToLogsV2: {
            datasourceUid: 'loki',
            customQuery: true,
            tags: [{ key: 'service.name', value: 'service_name' }],
            query: '{${__tags}} | trace_id = "${__trace.traceId}"'
          }
        }
      }
    }
    if (uid === 'loki') {
      return {
        uid,
        jsonData: {
          derivedFields: [{ datasourceUid: 'tempo', matcherType: 'label', matcherRegex: 'trace_id', url: '${__value.raw}' }]
        }
      }
    }
    if (uid === 'prometheus') return { uid }
    if (pathname.startsWith('/api/dashboards/uid/')) {
      return { meta: { folderTitle: 'NGB Platform' }, dashboard: dashboards.find(item => item.uid === uid) }
    }
    if (pathname.includes('/tempo/')) {
      assert.doesNotMatch(searchParams.get('q'), /\$/)
      return { traces: [] }
    }
    const query = searchParams.get('query')
    if (pathname.endsWith('/prometheus/api/v1/query')) {
      assert.ok(Number(searchParams.get('time')) > 0)
      assert.doesNotMatch(query, /rate\(|increase\(/)
      const result = active ? [{ metric, value: [1, '1'] }] : []
      return { status: 'success', data: { result } }
    }
    assert.ok(pathname.endsWith('/prometheus/api/v1/query_range'))
    queries.push(query)
    if (domain && query.startsWith('sum by (document_type)')) {
      return { status: 'success', data: { result: [{ ...samples[0], metric: { document_type: 'pm.lease' } }] } }
    }
    if (domain && query.startsWith('sum by (operation_code)') && !query.includes('a^')) {
      return { status: 'success', data: { result: [{ ...samples[0], metric: { operation_code: 'document.post' } }] } }
    }
    const result = active && !query.includes('a^') ? samples : []
    return { status: 'success', data: { result } }
  }

  const options = {
    env: { GRAFANA_DEFAULT_ADMIN_PASSWORD: 'test-only' },
    get: async (url, init) => {
      assert.equal(init.redirect, 'error')
      assert.equal(new URL(url).origin, 'http://127.0.0.1:5190')
      if (!init.headers.Authorization) {
        assert.equal(new URL(url).pathname, '/api/search')
        return new Response(null, { status: 401 })
      }
      assert.equal(init.headers.Authorization, 'Basic ' + Buffer.from('admin:test-only').toString('base64'))
      return Response.json(respond(new URL(url)))
    },
    pause: async ms => {
      assert.equal(ms, 2000)
      retries++
    },
    log: message => messages.push(message)
  }
  return { options, messages, queries, retries: () => retries }
}

test('anonymous access, invalid credentials and missing private passwords fail closed without retries', async () => {
  const { options, retries } = fixture()
  await assert.rejects(checkGrafana(['5190'], { ...options, env: {} }), /GRAFANA_DEFAULT_ADMIN_PASSWORD/)
  for (const status of [200, 401, 403]) {
    const get = async (url, { headers }) =>
      new Response(null, { status: headers.Authorization || status === 200 ? status : 401 })
    await assert.rejects(checkGrafana(['5190'], { ...options, get }),
      status === 200 ? /anonymous/ : /rejected credentials/)
  }
  assert.equal(retries(), 0)
})

test('all four local stacks use one demo login, with explicit overrides for an existing volume', async () => {
  const headers = new Set()
  for (const port of [3001, 3002, 3003, 3004]) {
    const get = async (url, { headers: request }) => {
      assert.equal(new URL(url).port, String(port))
      if (request.Authorization) headers.add(request.Authorization)
      return new Response(null, { status: 401 })
    }
    await assert.rejects(checkGrafana([String(port)], { get, env: {} }), /rejected credentials/)
    const env = { GRAFANA_DEFAULT_ADMIN_NAME: 'operator', GRAFANA_DEFAULT_ADMIN_PASSWORD: 'override' }
    await assert.rejects(checkGrafana([String(port)], { get, env }), /rejected credentials/)
  }
  assert.equal(headers.size, 2)
  assert.ok(headers.has('Basic ' + Buffer.from('operator:override').toString('base64')))
})

test('real dashboard expressions use escaped labels and reject each nonmatching filter', async () => {
  const { options, queries, messages } = fixture()
  await checkGrafana(['5190'], options)
  assert.match(messages.at(-1), /positive and negative filters/)
  assert.ok(queries.some(query => query.includes('http_server_request_duration_seconds_count{service_namespace="NGB",ngb_probe!="true"}')))
  assert.equal(queries.filter(query => query.includes('a^')).length, 9)
  assert.ok(queries.some(query => query.includes(String.raw`service_name=~"NGB\\.Smoke\\+API"`) &&
    query.includes(String.raw`service_instance_id=~"local\\(1\\)"`) &&
    query.includes(String.raw`deployment_environment_name=~"Dev\\.Test"`)))
})

test('only explicit provisioning accepts empty results', async () => {
  const { options, messages } = fixture({ active: false })
  await checkGrafana(['5190', '--provisioning-only'], options)
  assert.match(messages.at(-1), /Provisioning only/)
  await assert.rejects(checkGrafana(['5190'], options), /No recent NGB HTTP traffic/)
})

test('domain checks exercise document counts, all quantiles and operation filters on the loaded dashboards', async () => {
  const { options, messages, queries } = fixture({ domain: true })
  await checkGrafana(['5190', '--require-domain-filters'], options)
  const targets = dashboards.filter(item => item !== overview).flatMap(domainTargets)
  const documentTargets = targets.filter(item => item.variable === 'document')
  assert.equal(documentTargets.length, 5)
  const selected = queries.filter(query => query.includes(String.raw`document_type=~"pm\\.lease"`))
  assert.equal(selected.length, 5)
  for (const quantile of ['0.50', '0.95', '0.99']) {
    assert.ok(selected.some(query => query.startsWith('histogram_quantile(' + quantile)))
  }
  assert.ok(queries.some(query => query.includes(String.raw`operation_code=~"document\\.post"`)))
  assert.equal(queries.filter(query => query.includes('a^')).length, targets.length + 9)
  assert.match(messages.at(-2), /Verified 5 document/)
  await assert.rejects(checkGrafana(['5190', '--require-domain-filters'], fixture().options), /No recent activity for the document/)
})

test('missing selectors fail even without traffic and inactive labels are never counted as verified', async () => {
  const jobs = dashboards.find(item => item.uid === 'ngb-jobs-work-center')
  for (const [dashboard, title, label] of [
    [documents, 'Action attempts · duration', 'document_type=~"$document"'],
    [jobs, 'Jobs · lock acquisition', 'operation_code=~"$operation"']
  ]) {
    const copy = structuredClone(dashboard)
    const panel = copy.panels.find(item => item.title === title)
    panel.targets[1].expr = panel.targets[1].expr.replace(',' + label, '')
    assert.throws(() => domainTargets(copy), /ignores the/)
    panel.targets[1].expr = panel.targets[1].expr.replace(/\{[^}]+\}/, '')
    assert.throws(() => domainTargets(copy), /ignores the/)
  }

  const targets = domainTargets(documents)
  const values = [{ metric: { document_type: 'pm.lease' }, values: [[1, '2']] }]
  await assert.rejects(verifyDomainFilters(targets, async query =>
    query.startsWith('sum by (document_type)') ? values : [], false), /No positive sample/)
  await assert.rejects(verifyDomainFilters(targets, async () => values, false), /ignores the document/)
  await assert.rejects(verifyDomainFilters(targets, async query =>
    query.includes('a^') ? [] : values, true), /No recent activity for the operation/)
})

test('strict checks reject document outcomes without duration samples', async () => {
  const targets = dashboards.filter(item => item !== overview).flatMap(domainTargets)
  const metric = { document_type: 'pm.lease', operation_code: 'document.post' }
  const active = [{ metric, values: [[1, '2']] }]
  const queryRange = async query =>
    query.includes('a^') || query.includes('ngb_document_action_duration_') ? [] : active

  const verified = await verifyDomainFilters(targets, queryRange, false)
  assert.equal(verified.document, 2)
  assert.ok(verified.operation > 0)
  await assert.rejects(verifyDomainFilters(targets, queryRange, true), /Missing document outcome or duration/)
})

test('a first sample verifies both totals without claiming recent traffic', async () => {
  const targets = domainTargets(documents)
  const totals = targets.filter(target => target.instant)
  assert.equal(totals.length, 2)
  const queryRange = async query => {
    if (query.includes('a^') || query.includes('rate(')) return []
    const metric = { document_type: 'crm.activity_log', operation_code: 'document.post' }
    return [{ metric, values: [[1, '1']] }]
  }

  assert.deepEqual(await verifyDomainFilters(targets, queryRange, false), { document: 1, operation: 1 })
  await assert.rejects(verifyDomainFilters(targets, queryRange, true), /No recent activity/)
  for (const { query, expr } of totals) {
    assert.doesNotMatch(query, /rate\(|increase\(/)
    assert.doesNotMatch(expr, /rate\(|increase\(/)
    const panel = documents.panels.find(item => item.targets[0].expr === expr)
    assert.match(panel.title, /since instance start/)
    assert.equal(panel.targets[0].range, false)
    assert.equal(panel.targets[0].format, 'table')
    assert.equal(panel.transformations[0].options.renameByName.Value, 'Total')
  }
})

test('document filters cascade and apply only to dimensions present on the metric', () => {
  const variables = new Map(documents.templating.list.map(item => [item.name, item]))
  for (const [name, tag] of [['document', 'document_type'], ['action', 'action_code'], ['outcome', 'outcome']]) {
    const variable = variables.get(name)
    assert.equal(variable.allValue, '.*')
    assert.equal(variable.multi, true)
    assert.equal(variable.query.query, variable.definition)
    assert.ok(variable.definition.endsWith(', ' + tag + ')'))
  }
  assert.ok(variables.get('action').definition.includes('document_type=~"$document"'))
  assert.ok(variables.get('outcome').definition.includes('action_code=~"$action"'))

  for (const { expr, variable } of domainTargets(documents)) {
    if (variable === 'operation') {
      assert.doesNotMatch(expr, /\$(document|action|outcome)\b/)
      continue
    }
    assert.ok(expr.includes('action_code=~"$action"'))
    assert.equal(expr.includes('outcome=~"$outcome"'), expr.includes('ngb_document_action_results_total'))
  }
  assert.throws(() => renderQuery('${unregistered:regex}'), /Unresolved/)
})

test('recent document tables use matching spans and retain the native Tempo trace links', () => {
  const panels = documents.panels
  assert.equal(new Set(panels.map(panel => panel.id)).size, panels.length)
  const filters = {
    environment: 'Development', service: 'NGB[.]CRM[.]Api', instance: 'demo',
    document: 'crm[.]activity_log', action: '(post|unpost)', outcome: 'committed'
  }
  for (const title of ['Recent Document Actions', 'Recent Document Operations']) {
    const panel = panels.find(item => item.title === title)
    const target = panel.targets[0]
    assert.equal(target.datasource.uid, 'tempo')
    assert.equal(target.tableType, 'spans')
    assert.ok(target.spss > 1)
    const query = renderQuery(target.query, filters)
    assert.ok(query.includes('with (most_recent=true)'))
    assert.doesNotMatch(query, /status = error|duration >|\$/)
    for (const value of Object.values(filters)) assert.ok(query.includes(value), value)
    const columns = panel.transformations[0].options
    assert.equal(columns.renameByName['Span ID'], 'Trace')
    assert.equal(columns.renameByName['Start time'], 'Time')
    assert.ok(!columns.excludeByName.traceIdHidden)
    assert.deepEqual(panel.options.sortBy, [{ displayName: 'Time', desc: true }])
    const trace = panel.fieldConfig.overrides.find(item => item.matcher.options === 'Trace')
    assert.ok(!trace.properties.some(property => property.id === 'links'))
  }
})

test('action results include unresolved failures and operation filters preserve standalone reads', () => {
  const query = title => documents.panels.find(panel => panel.title === title).targets[0].query
  const actions = renderQuery(query('Recent Document Actions'))
  assert.match(actions, /name = "document\.action\.execute"/)
  assert.ok(actions.includes('select(span.ngb.document.type, span.ngb.document.action, span.outcome)'))
  for (const tag of ['type', 'action']) {
    assert.ok(actions.includes('span.ngb.document.' + tag + ' = nil && "unknown" =~ `.*`'))
  }

  const operations = renderQuery(query('Recent Document Operations'), { operation: 'document[.]post' })
  assert.ok(operations.includes('name =~ `document[.]post`'))
  assert.ok(operations.includes('kind = server && span.url.path =~ `.*/api/documents/'))
  assert.ok(operations.includes('>> { name =~ "document[.][a-z_]+" }'))
  assert.ok(operations.includes('"" =~ `.*` && "" =~ `.*` && "" =~ `.*`'))
  const lifecycle = new RegExp('^' + operations.match(/>> \{ name =~ "([^"]+)"/)[1] + '$')
  for (const name of ['create_draft', 'update_draft', 'get_by_id', 'post', 'unpost', 'repost', 'delete_draft']) {
    assert.match('document.' + name, lifecycle)
  }
  for (const name of ['document.action.execute', 'catalog.update', 'transaction.commit']) {
    assert.doesNotMatch(name, lifecycle)
  }
})

test('each receiver provisions application dashboards only from its own read-only directory', async () => {
  const stacks = ['pm', 'crm', 'ab', 'trade'].map(name => [`docker-compose.${name}.yml`, `docker/${name}/grafana`])
  stacks.push(['packaging/templates/content/compose.yaml', 'infrastructure/application-dashboards'])
  for (const [file, directory] of stacks) {
    const compose = await readFile(new URL('../../' + file, import.meta.url), 'utf8')
    const mounts = compose.split('\n').map(line => line.trim()).filter(line => line.includes(':/otel-lgtm/ngb/application'))
    assert.deepEqual(mounts, ['- ./' + directory + ':/otel-lgtm/ngb/applications/NGB Application:ro'])
    for (const [key, value] of Object.entries({
      GF_AUTH_ANONYMOUS_ENABLED: false, GF_USERS_ALLOW_SIGN_UP: false, GF_AUTH_BASIC_ENABLED: true,
      GF_AUTH_BASIC_PASSWORD_POLICY: true, GF_AUTH_DISABLE_LOGIN_FORM: false
    })) {
      assert.ok(compose.includes(`${key}: "${value}"`))
    }
    assert.match(compose, /GF_SECURITY_ADMIN_PASSWORD: \$\{GRAFANA_DEFAULT_ADMIN_PASSWORD:\?/)
    assert.ok(compose.includes(':/otel-lgtm/loki-config.yaml:ro'))
    const grafana = file.endsWith('compose.yaml') ? 'infrastructure/grafana' : 'docker/grafana'
    assert.ok(compose.includes(`./${grafana}/dashboards:/otel-lgtm/ngb/dashboards:ro`))
    assert.ok(compose.includes(`./${grafana}/tempo-config.yaml:/otel-lgtm/tempo-config.yaml:ro`))
    assert.ok(compose.includes('Observability__Logs__Enabled: "${OBSERVABILITY_LOGS_ENABLED:-false}"'))
    assert.ok(compose.includes('Observability__Http__CaptureQueryString: "${OBSERVABILITY_HTTP_CAPTURE_QUERY_STRING:-false}"'))
    assert.ok(compose.includes('Observability__Http__CaptureRequestBody: "${OBSERVABILITY_HTTP_CAPTURE_REQUEST_BODY:-false}"'))
    assert.ok(compose.includes('Observability__Http__MaxRequestBodyBytes: "${OBSERVABILITY_HTTP_MAX_REQUEST_BODY_BYTES:-8192}"'))
  }
  const provider = await readFile(new URL('../provisioning/ngb.yaml', directory), 'utf8')
  assert.doesNotMatch(provider, /folder: NGB Application/)
  assert.match(provider, /path: \/otel-lgtm\/ngb\/applications\n\s+foldersFromFilesStructure: true/)
})

test('Loki and Tempo listen on loopback for both HTTP and gRPC', async () => {
  for (const service of ['loki', 'tempo']) {
    const config = await readFile(new URL(`../${service}-config.yaml`, directory), 'utf8')
    const server = config.match(/^server:\n((?:[ \t]+.*\n)+)/m)[1]
    for (const protocol of ['http', 'grpc']) {
      assert.ok(server.split('\n').includes(`  ${protocol}_listen_address: 127.0.0.1`))
    }
  }
})

test('overview separates health probes, outbound calls, runtime and export diagnostics', () => {
  const rows = overview.panels.filter(panel => panel.type === 'row')
  const all = overview.panels.concat(rows.flatMap(row => row.panels))
  assert.equal(new Set(all.map(panel => panel.id)).size, all.length)

  for (const [name, metrics] of [
    ['Outgoing HTTP', ['http_client_request_duration_seconds_count', 'http_client_request_duration_seconds_bucket',
      'http_client_active_requests', 'http_client_request_time_in_queue_seconds_bucket']],
    ['.NET Runtime', ['dotnet_gc_collections_total', 'dotnet_gc_pause_time_seconds_total',
      'dotnet_gc_heap_allocated_bytes_total', 'dotnet_gc_last_collection_heap_size_bytes',
      'dotnet_thread_pool_thread_count', 'dotnet_thread_pool_queue_length']],
    ['Telemetry delivery', ['ngb_otlp_export_failures_total', 'ngb_otlp_queue_dropped_total', 'ngb_otlp_last_success_seconds',
      'ngb_otlp_serialization_dropped_total', 'ngb_otlp_size_dropped_total', 'ngb_otlp_rejected_total']]
  ]) {
    const row = rows.find(item => item.title === name)
    assert.ok(row.collapsed)
    const queries = row.panels.flatMap(panel => panel.targets.map(target => target.expr))
    for (const metric of metrics) assert.ok(queries.some(query => query.includes(metric + '{')), metric)
    for (const query of queries) {
      assert.ok(query.includes('service_name=~"$service"'))
      assert.ok(query.includes('deployment_environment_name=~"$environment"'))
      assert.ok(query.includes('service_instance_id=~"$instance"'))
    }
  }

  const probes = all.find(panel => panel.title === 'Health probes · failed checks')
  assert.equal(probes.targets.length, 2)
  for (const panel of all) {
    for (const { expr } of panel.targets ?? []) {
      if (!/http_(client|server)_request_duration_seconds/.test(expr)) continue
      if (panel === probes) assert.ok(expr.includes('ngb_probe="true",http_response_status_code!~"2.."'))
      else assert.ok(expr.includes('ngb_probe!="true"'), panel.title)
    }
  }
})

test('Collector diagnostics cover all signals independently of application filters', () => {
  const row = overview.panels.find(panel => panel.title === 'Collector · all services')
  assert.ok(row.collapsed)
  const expressions = row.panels.flatMap(panel => panel.targets.map(target => target.expr))
  for (const query of expressions) {
    assert.ok(query.includes('service_name="otelcol-contrib"'))
    assert.doesNotMatch(query, /\$(service|environment|instance)/)
    if (query.includes('otelcol_receiver_')) assert.ok(query.includes('receiver="otlp"'))
  }
  for (const signal of ['log_records', 'spans', 'metric_points']) {
    for (const action of ['receiver_accepted', 'receiver_failed', 'receiver_refused',
      'exporter_sent', 'exporter_enqueue_failed', 'exporter_send_failed']) {
      assert.ok(expressions.some(query => query.includes(`otelcol_${action}_${signal}_total{`)))
    }
  }
  assert.ok(expressions.some(query => /otelcol_exporter_queue_size.*\/.*otelcol_exporter_queue_capacity.*> 0/.test(query)))
})

test('trace panels explain both available log destinations', () => {
  const panels = dashboards.flatMap(dashboard => dashboard.panels)
    .filter(panel => panel.description?.startsWith('Sampled traces only.'))
  assert.equal(panels.length, 10)
  for (const panel of panels) assert.match(panel.description, /Related logs.*Loki.*Seq.*@TraceId/)
})

test('Tempo keeps query listeners private and preserves long statements for the slow SQL panel', async () => {
  const tempo = await readFile(new URL('../tempo-config.yaml', directory), 'utf8')
  assert.match(tempo, /^  http_listen_address: 127\.0\.0\.1$/m)
  assert.match(tempo, /^  grpc_listen_address: 127\.0\.0\.1$/m)
  assert.match(tempo, /^distributor:\n(?:  #.*\n)*  max_attribute_bytes: 0$/m)

  const database = dashboards.find(item => item.uid === 'ngb-database-performance')
  const slowSql = database.panels.find(panel => panel.title.startsWith('Slow SQL'))
  assert.equal(slowSql.datasource.uid, 'tempo')
  assert.match(slowSql.description, /db\.query\.text/)
})

test('missing dashboard fails after the bounded startup wait', async () => {
  const { options, retries } = fixture({ ready: false })
  await assert.rejects(checkGrafana(['5190'], options), /Missing dashboard/)
  assert.equal(retries(), 29)
})

test('invalid options and unknown template variables fail before querying', async () => {
  await assert.rejects(checkGrafana(['5190', '--skip']), /Usage/)
  await assert.rejects(checkGrafana(['80']), /local Grafana port/)
  assert.throws(() => renderQuery('sum($unregistered)'), /Unresolved/)
})

test('idle, unlabelled and nonfinite samples cannot establish traffic', async () => {
  const series = [
    { metric: {}, values: [[1, '8']] },
    { metric, values: [[1, '0'], [2, 'NaN'], [3, '+Inf']] }
  ]
  await assert.rejects(verifyTraffic(overview, async () => series), /No recent NGB HTTP traffic/)
})

test('a missing panel, empty P95 or ignored filter breaks the smoke test', async () => {
  await assert.rejects(verifyTraffic({ panels: [] }, async () => samples), /Missing overview panel/)
  await assert.rejects(verifyTraffic(overview, async query =>
    query.includes('a^') || query.includes('histogram_quantile') ? [] : samples), /No positive finite samples for HTTP P95/)
  await assert.rejects(verifyTraffic(overview, async () => samples), /ignores the environment filter/)
})

test('all shared Work Center gauges select one fresh replica per environment and service', () => {
  const jobs = dashboards.find(item => item.uid === 'ngb-jobs-work-center')
  const filters = { environment: 'Test', service: 'Api', instance: 'A|B' }
  const labels = '{service_namespace="NGB",service_name=~"Api",deployment_environment_name=~"Test",service_instance_id=~"A|B"}'
  const group = 'deployment_environment_name,service_name'
  const snapshot = 'ngb_work_center_snapshot_timestamp_seconds' + labels
  const latest = `topk by (${group}) (1, ${snapshot} >= time() - 90)`

  for (const [title, gauge] of [
    ['Outbox · pending', 'ngb_outbox_pending'],
    ['Outbox · failed', 'ngb_outbox_failed'],
    ['Outbox · oldest pending event', 'ngb_outbox_oldest_age_seconds'],
    ['Work Center · open tasks', 'ngb_work_center_tasks_open'],
    ['Work Center · overdue tasks', 'ngb_work_center_tasks_overdue']
  ]) {
    const panel = jobs.panels.find(item => item.title === title)
    const selected = `${gauge}${labels} and on(${group},service_instance_id) ${latest}`
    assert.equal(renderQuery(panel.targets[0].expr, filters), `max by (${group}) (${selected})`, title)
  }

  const age = jobs.panels.find(item => item.title === 'Work Center · snapshot age')
  assert.equal(renderQuery(age.targets[0].expr, filters), 'time() - ' + snapshot)
})

test('job panels keep counters and final samples separate across instances', () => {
  const jobs = dashboards.find(item => item.title === 'Background Jobs & Work Center')
  const expression = title => jobs.panels.find(panel => panel.title === title).targets[0].expr
  const increments = expression('Jobs · increments')
  const values = expression('Jobs · final values')
  const failures = expression('Jobs · notification failures')
  assert.match(increments, /sum by \(job_metric\) \(rate\(ngb_job_increments_total\{/)
  assert.match(values, /rate\(ngb_job_values_sum\{.* \/ .*rate\(ngb_job_values_count\{.* > 0\)/)
  assert.match(failures, /rate\(ngb_job_notification_failures_total\{/)

  for (const query of [increments, values, failures]) {
    const filtered = renderQuery(query, { environment: 'Test', service: 'Jobs', instance: 'Worker' })
    assert.ok(filtered.includes('service_namespace="NGB"'))
    assert.ok(filtered.includes('service_name=~"Jobs"'))
    assert.ok(filtered.includes('deployment_environment_name=~"Test"'))
    assert.ok(filtered.includes('service_instance_id=~"Worker"'))
  }
  assert.ok(expression('Jobs · lock acquisition').includes('job[.](lock|execution_lock)'))
})

test('lock retries, acquisition outcomes and MCP tools use separate registered dimensions', () => {
  const database = dashboards.find(item => item.title === 'Database Performance')
  const retries = database.panels.find(panel => panel.title === 'Advisory locks · retries')
  const outcomes = database.panels.find(panel => panel.title === 'Advisory locks · outcomes')
  const calls = overview.panels.find(panel => panel.title === 'MCP · calls')
  assert.match(retries.targets[0].expr, /rate\(ngb_lock_retries_total\{/)
  assert.match(outcomes.targets[0].expr, /sum by \(lock_category,outcome\).*lock_category!=""/)
  assert.match(calls.targets[0].expr, /sum by \(mcp_tool_name,outcome\)/)
})

test('domain error panels restrict failed spans while the platform overview stays global', () => {
  function errorQuery(dashboard) {
    return dashboard.panels.flatMap(panel => panel.targets ?? [])
      .find(target => target.query?.includes('status = error')).query
  }

  const domains = [
    ['ngb-documents-and-catalogs', ['document.action.execute', 'catalog.update', 'lock.document.acquire',
      'audit.write', 'idempotency.complete', 'outbox.publish']],
    ['ngb-accounting-and-registers', ['accounting.balances.validate', 'journal.post_approved',
      'operational_register.write', 'reference_register.handler', 'period.close_month']]
  ]
  const unrelated = ['ai.model.round', 'mcp.tool.call', 'job.execute', 'transaction.commit', 'report.execute']
  for (const [uid, included] of domains) {
    const query = errorQuery(dashboards.find(item => item.uid === uid))
    const pattern = query.match(/status = error && name =~ "([^"]+)"/)[1]
    const filter = new RegExp(`^(?:${pattern})$`)
    for (const name of included) assert.match(name, filter)
    for (const name of unrelated) assert.doesNotMatch(name, filter)
    for (const [other, names] of domains) {
      if (other === uid) continue
      for (const name of names) {
        assert.doesNotMatch(name, filter)
      }
    }
  }
  assert.doesNotMatch(errorQuery(overview), /&& name =~/)
})
