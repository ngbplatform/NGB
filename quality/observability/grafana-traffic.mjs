import assert from 'node:assert/strict'

const activeRequests = 'sum by (deployment_environment_name,service_name,service_instance_id) ' +
  '(rate(http_server_request_duration_seconds_count{service_namespace="NGB",ngb_probe!="true"}[2m]))'

const required = [
  ['Runtime working set', /dotnet_process_memory_working_set_bytes\{/],
  ['HTTP request rate', /sum by \(service_name\) \(rate\(http_server_request_duration_seconds_count\{/],
  ['HTTP P95', /histogram_quantile\(0\.95,.*http_server_request_duration_seconds_bucket\{/]
]

const domainMetrics = new Set([
  'ngb_document_action_results_total',
  'ngb_document_action_duration_milliseconds_bucket',
  'ngb_operation_duration_seconds_count',
  'ngb_operation_duration_seconds_bucket',
  'ngb_lock_retries_total'
])

function hasPositiveSample(series) {
  return series.values.some(([, value]) => Number.isFinite(Number(value)) && Number(value) > 0)
}

function literal(value) {
  // The quoted PromQL string contains a regular expression. Escape both layers.
  return JSON.stringify(value.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')).slice(1, -1)
}

// Use the native metric selector to find a real label before testing the panel's
// aggregation. In particular, histogram_quantile can drop the selected label.
export function domainTargets(dashboard) {
  const targets = []
  for (const panel of dashboard.panels) {
    for (const { expr, instant } of panel.targets) {
      const match = expr?.match(/\b(ngb_[a-z_]+)(\{[^}]+\})?/)
      if (!match || !domainMetrics.has(match[1])) continue

      const [, metric, selector = ''] = match
      const document = metric.startsWith('ngb_document_action_')
      const variable = document ? 'document' : 'operation'
      const label = document ? 'document_type' : 'operation_code'
      const name = dashboard.title + ' / ' + panel.title
      assert.ok(dashboard.templating.list.some(item => item.name === variable), name + ' lacks ' + variable)
      assert.ok(selector.includes(label + '=~"$' + variable + '"'), name + ' ignores the ' + variable + ' filter')

      const counter = metric.replace(/_bucket$/, '_count')
      // An instant total can be positive even if the first sample is the only one.
      const sample = instant ? counter + selector : `rate(${counter}${selector}[2m])`
      const query = renderQuery(`sum by (${label}) (${sample})`)
      targets.push({ expr, query, variable, label, name, instant })
    }
  }
  return targets
}

export async function verifyDomainFilters(targets, queryRange, requireBoth) {
  const active = new Map()
  const verified = { document: 0, operation: 0 }
  const recent = new Set()
  for (const { expr, query, variable, label, name, instant } of targets) {
    if (!active.has(query)) {
      const series = await queryRange(query)
      active.set(query, series.find(item => item.metric[label] && hasPositiveSample(item)))
    }

    const sample = active.get(query)
    if (!sample) continue

    const value = literal(sample.metric[label])
    const selected = await queryRange(renderQuery(expr, { [variable]: value }))
    assert.ok(selected.some(hasPositiveSample), 'No positive sample for ' + name + ' with the selected ' + variable)
    const excluded = await queryRange(renderQuery(expr, { [variable]: 'a^' }))
    assert.equal(excluded.length, 0, name + ' ignores the ' + variable + ' filter')
    verified[variable]++
    if (!instant) recent.add(variable)
  }

  if (requireBoth) {
    for (const variable of Object.keys(verified)) {
      assert.ok(recent.has(variable), 'No recent activity for the ' + variable + ' filter')
    }
    const documents = targets.filter(target => target.variable === 'document')
    assert.equal(verified.document, documents.length, 'Missing document outcome or duration samples')
  }
  return verified
}

export function renderQuery(expression, filters = {}) {
  const variables = /\$(service|environment|instance|operation|document|action|outcome)\b/g
  const query = expression.replaceAll('$__rate_interval', '2m')
    .replace(/\$\{(\w+):regex\}/g, (_, key) => '$' + key)
  assert.ok(!query.replace(variables, '').includes('$'), 'Unresolved dashboard filter')
  return query.replace(variables, (_, key) => filters[key] ?? '.*')
}

export async function verifyTraffic(overview, queryRange) {
  const candidates = await queryRange(activeRequests)
  const active = candidates.find(series => {
    const { deployment_environment_name, service_name, service_instance_id } = series.metric
    return deployment_environment_name && service_name && service_instance_id && hasPositiveSample(series)
  })
  assert.ok(active, 'No recent NGB HTTP traffic with environment, service and instance labels. ' +
    'Send requests across two export intervals.')

  const filters = {
    environment: literal(active.metric.deployment_environment_name),
    service: literal(active.metric.service_name),
    instance: literal(active.metric.service_instance_id)
  }
  const targets = overview.panels.flatMap(panel => panel.targets ?? [])
  for (const [name, pattern] of required) {
    const target = targets.find(item => pattern.test(item.expr))
    assert.ok(target, 'Missing overview panel for ' + name)
    const series = await queryRange(renderQuery(target.expr, filters))
    assert.ok(series.some(hasPositiveSample), 'No positive finite samples for ' + name)

    for (const key of Object.keys(filters)) {
      // This RE2 expression cannot match any string, including an absent label.
      const excluded = await queryRange(renderQuery(target.expr, { ...filters, [key]: 'a^' }))
      assert.equal(excluded.length, 0, name + ' ignores the ' + key + ' filter')
    }
  }
}
