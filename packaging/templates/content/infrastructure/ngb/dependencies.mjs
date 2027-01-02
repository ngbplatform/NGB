import assert from 'node:assert/strict'
import { createHash } from 'node:crypto'
import { isDeepStrictEqual } from 'node:util'
import policy from './dependency-policy.json' with { type: 'json' }

export const nodeRange = `>=${policy.nodeMajor} <${policy.nodeMajor + 1}`
export const npmRange = `>=${policy.minimumNpm}`
export const npmCiArgs = ['ci', '--strict-allow-scripts', '--workspaces=false']

const stableVersion = /^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$/

export function nodeRuntimeCheck(version) {
  const stable = stableVersion.exec(version)
  const supported = stable !== null && Number(stable[1]) === policy.nodeMajor
  return {
    id: 'tools.node',
    required: true,
    state: supported ? 'passed' : 'failed',
    message: `Detected Node.js ${version}. NGB requires a stable Node.js release in the range ${nodeRange}.`,
  }
}

export function npmRuntimeCheck(version) {
  const valid = stableVersion.test(version)
  const minimum = policy.minimumNpm.split('.').map(Number)
  const parts = version.split('.').map(Number)
  const difference = parts.findIndex((part, index) => part !== minimum[index])
  const supported = valid && (difference === -1 || parts[difference] > minimum[difference])
  return {
    id: 'tools.npm',
    required: true,
    state: supported ? 'passed' : 'failed',
    message: supported
      ? `Detected npm ${version} (required ${npmRange}).`
      : `Detected npm ${valid ? version : 'unavailable or invalid'}. `
        + `Use stable npm ${npmRange} for install script policies. Check npm --version and retry.`,
  }
}

function affectedPackages(lock) {
  const affected = []
  for (const [path, item] of Object.entries(lock.packages)) {
    const name = path.split('node_modules/').at(-1)
    const rules = policy.npm.filter(rule => rule.name === name)
    if (!rules.length) continue
    assert.match(item.version, /^\d+\.\d+\.\d+$/, `Review non-standard dependency at ${path}.`)
    const [major, minor, patch] = item.version.split('.').map(Number)
    const rule = rules.find(rule => rule.major === major)
    if (!rule) continue
    const [target, floor, revision] = rule.minimum.split('.').map(Number)
    if (major < target || minor < floor || minor === floor && patch < revision) {
      affected.push({ path, name, from: item.version, minimum: rule.minimum })
    }
  }
  return affected
}

export function verifyDependencyPolicy(version, lock) {
  if (version !== policy.target) return
  const remaining = affectedPackages(lock)
  assert.equal(remaining.length, 0, `Unresolved dependency upgrades: ${JSON.stringify(remaining)}`)
}

export function planDependencies(files, target, manifest, changes, serialize) {
  const actions = []
  if (target !== policy.target) return actions
  const engine = manifest.engines?.node
  if (policy.previousEngines.includes(engine)) {
    manifest.engines.node = nodeRange
    actions.push({ path: 'web/package.json', name: 'node', from: engine, to: nodeRange })
    if (!Object.hasOwn(manifest.engines, 'npm')) {
      manifest.engines.npm = npmRange
      actions.push({ path: 'web/package.json', name: 'npm', from: null, to: npmRange })
    }
  }
  const override = manifest.overrides?.['js-beautify']
  if (isDeepStrictEqual(override, policy.previousOverrides)) {
    delete manifest.overrides['js-beautify']
    if (!Object.keys(manifest.overrides).length) delete manifest.overrides
    actions.push({ path: 'web/package.json', name: 'overrides.js-beautify', from: override, to: null })
  }

  // Preserve application ranges and unrelated resolutions. npm resolves these entries
  // against their actual parents in the isolated stage, then ci checks the result.
  const path = 'web/package-lock.json'
  if (files[path]) {
    const lock = JSON.parse(files[path])
    if (!Object.hasOwn(manifest, 'allowScripts')) {
      for (const script of policy.installScripts) {
        const installed = lock.packages[`node_modules/${script.name}`]
        if (installed?.version !== script.version || installed.resolved !== script.resolved
          || installed.integrity !== script.integrity) continue
        const key = `${script.name}@${script.version}`
        manifest.allowScripts ??= {}
        manifest.allowScripts[key] = script.allow
        actions.push({ path: 'web/package.json', name: 'allowScripts.' + key, from: null, to: script.allow })
      }
    }

    const affected = affectedPackages(lock)
    for (const entry of affected) {
      const item = lock.packages[entry.path]
      assert.ok(item.resolved?.startsWith('https://registry.npmjs.org/'),
        `Review custom source for ${entry.path} before upgrading.`)
      const direct = manifest.devDependencies?.[entry.name] ?? manifest.dependencies[entry.name]
      assert.ok(!direct || !/^[=v]?\d+\.\d+\.\d+$/.test(direct) || entry.path !== 'node_modules/' + entry.name,
        `Review pinned ${entry.name} in web/package.json. The required minimum is ${entry.minimum}.`)
      delete lock.packages[entry.path]
    }
    if (affected.length) changes[path] = serialize(lock, files[path])
    actions.push(...affected)
  }

  for (const rule of policy.dockerfiles) {
    const current = files[rule.path]
    if (current === undefined) continue
    const normalized = current.replaceAll('\r\n', '\n')
    if (createHash('sha256').update(normalized).digest('hex') !== rule.previousSha256) {
      assert.ok(normalized.replace(/^\s*#.*$/gm, '').includes(rule.required),
        `Customized ${rule.path}: configure ${rule.required} manually before upgrading. No files changed.`)
      continue
    }
    const replacement = normalized.replace(rule.before, rule.after)
    changes[rule.path] = current.includes('\r\n') ? replacement.replaceAll('\n', '\r\n') : replacement
    actions.push({ path: rule.path, name: rule.required, from: rule.before, to: rule.after })
  }
  return actions
}
