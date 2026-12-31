import assert from 'node:assert/strict'
import { mkdir, mkdtemp, readdir, readFile, realpath, rm, symlink, writeFile } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { dirname, join } from 'node:path'
import test from 'node:test'
import { codexSkillSetting, discoverAgentClients, verifyClaudePersonalGuidance } from './agent-clients.mjs'

test('agent preflight requires pinned, authenticated clients and strips API credentials', async t => {
  const root = await mkdtemp(join(tmpdir(), 'ngb-agent-clients-'))
  t.after(() => rm(root, { recursive: true, force: true }))
  const matrix = { platform: process.platform, architecture: process.arch, clients: ['codex', 'claude'] }
  const profiles = Object.fromEntries(matrix.clients.map(client => [client, {
    discovery: { clientVersion: '1.2.3' }, development: { clientVersion: '1.2.3' }, upgrade: { clientVersion: '1.2.3' },
  }]))
  for (const [family, profile] of Object.entries(profiles.codex)) {
    profile.id = family
    profile.bundledSkillsEnabled = false
  }
  for (const profile of Object.values(profiles.claude)) {
    profile.settingSources = ['project']
    profile.settings = { syncClaudeAiSkills: false }
  }
  const source = { HOME: root, PATH: root, OPENAI_API_KEY: 'must-not-propagate', ANTHROPIC_API_KEY: 'must-not-propagate' }
  const install = async (client, { version = '1.2.3', loggedIn = true } = {}) => {
    const path = join(root, client)
    await writeFile(path, `#!${process.execPath}
const assert = require('node:assert/strict')
assert.equal(process.env.OPENAI_API_KEY, undefined)
assert.equal(process.env.ANTHROPIC_API_KEY, undefined)
assert.equal(process.env.DISABLE_AUTOUPDATER, '1')
if (process.argv[2] === '--version') console.log(${JSON.stringify(client === 'codex' ? `codex-cli ${version}` : `${version} (Claude Code)`)})
else console.log(${JSON.stringify(client === 'codex' ? loggedIn ? 'Logged in using ChatGPT' : 'Not logged in'
      : JSON.stringify({ loggedIn, authMethod: 'claude.ai' }))})
`, { mode: 0o700 })
    source[`NGB_AI_${client.toUpperCase()}_BINARY`] = path
  }
  await install('codex')
  await install('claude')
  const clients = await discoverAgentClients(root, matrix, profiles, source)
  assert.deepEqual(Object.keys(clients), matrix.clients)
  assert.match(clients.codex.sha256, /^[a-f0-9]{64}$/)
  for (const profile of Object.values(profiles.codex)) {
    profile.bundledSkillsEnabled = true
    await assert.rejects(discoverAgentClients(root, matrix, profiles, source), new RegExp('Disable bundled Codex skills in ' + profile.id))
    profile.bundledSkillsEnabled = false
  }
  const commands = join(root, '.claude', 'commands')
  await mkdir(commands, { recursive: true })
  const command = join(commands, 'personal.md')
  await writeFile(command, 'fixture')
  await assert.rejects(discoverAgentClients(root, matrix, profiles, source), /Unexpected personal Claude guidance/)
  await rm(command)
  await install('codex', { version: '9.9.9' })
  await assert.rejects(discoverAgentClients(root, matrix, profiles, source), /Install the frozen codex/)
  await install('codex', { loggedIn: false })
  await assert.rejects(discoverAgentClients(root, matrix, profiles, source), /Logged in using ChatGPT/)
  await install('codex')
  await install('claude', { loggedIn: false })
  await assert.rejects(discoverAgentClients(root, matrix, profiles, source), /Sign in to Claude/)
  const reviewer = { claude: { review: { clientVersion: '1.2.3' } } }
  const reviewOnly = { ...matrix, clients: ['claude'] }
  const cached = await discoverAgentClients(root, reviewOnly, reviewer, source, { authenticate: false })
  assert.equal(cached.claude.version, '1.2.3')
  assert.match(cached.claude.sha256, /^[a-f0-9]{64}$/)
  await assert.rejects(discoverAgentClients(root, reviewOnly, reviewer, source), /Sign in to Claude/)
  await assert.rejects(discoverAgentClients(root, { ...matrix, platform: 'unsupported' }, profiles, source), /terminal environment/)
  source.NGB_AI_CODEX_BINARY = join(root, 'missing')
  await assert.rejects(discoverAgentClients(root, matrix, profiles, source), { code: 'ENOENT' })
})

test('Codex profiles keep bundled skills disabled when the CLI refreshes its cache between attempts', async t => {
  const root = await mkdtemp(join(tmpdir(), 'ngb-codex-skills-'))
  t.after(() => rm(root, { recursive: true, force: true }))
  const profiles = []
  for (const family of ['discovery', 'development', 'upgrade']) {
    profiles.push(JSON.parse(await readFile(new URL(`./codex-${family}-profile.json`, import.meta.url), 'utf8')))
  }
  const system = join(root, '.system')
  const runtime = join(root, 'codex-primary-runtime')
  await mkdir(runtime)
  await mkdir(join(system, 'imagegen'), { recursive: true })
  const statusline = join(system, 'create-statusline')
  await mkdir(statusline)
  assert.equal(await codexSkillSetting(root, ...profiles), 'skills.bundled.enabled=false')
  await rm(statusline, { recursive: true })
  for (const profile of profiles) {
    assert.equal(await codexSkillSetting(root, profile), 'skills.bundled.enabled=false')
  }
  await mkdir(join(system, 'new-bundled-skill'))
  assert.equal(await codexSkillSetting(root, ...profiles), 'skills.bundled.enabled=false')

  await mkdir(join(runtime, 'personal'))
  await assert.rejects(codexSkillSetting(root, ...profiles), /Unexpected personal Codex runtime skills/)
  await rm(runtime, { recursive: true })
  await mkdir(join(root, 'custom'))
  await assert.rejects(codexSkillSetting(root, ...profiles), /Unexpected personal Codex skill source/)
})

test('Claude profiles exclude account-synced caches and reject personal guidance', async t => {
  const root = await mkdtemp(join(tmpdir(), 'ngb-claude-guidance-'))
  t.after(() => rm(root, { recursive: true, force: true }))
  const profiles = []
  for (const family of ['discovery', 'development', 'upgrade']) {
    profiles.push(JSON.parse(await readFile(new URL(`./claude-${family}-profile.json`, import.meta.url), 'utf8')))
  }
  for (const cache of ['synced', '.trash']) {
    const skill = join(root, 'skills', cache, 'account', 'sample')
    await mkdir(skill, { recursive: true })
    await writeFile(join(skill, 'SKILL.md'), 'fixture')
  }
  await verifyClaudePersonalGuidance(root, ...profiles)

  const [profile] = profiles
  await assert.rejects(verifyClaudePersonalGuidance(root, { ...profile, settingSources: ['project', 'user'] }),
    /only project settings/)
  await assert.rejects(verifyClaudePersonalGuidance(root, { ...profile, settings: { syncClaudeAiSkills: true } }),
    /Disable synced Claude skills/)

  for (const name of ['CLAUDE.md', 'skills/personal', 'commands/personal.md', 'agents/personal.md']) {
    const path = join(root, name)
    if (name.startsWith('skills/')) {
      await mkdir(path)
    } else {
      await mkdir(dirname(path), { recursive: true })
      await writeFile(path, 'fixture')
    }
    await assert.rejects(verifyClaudePersonalGuidance(root, ...profiles), /Unexpected personal Claude guidance/)
    await rm(path, { recursive: true })
  }
  const cache = join(root, 'skills', 'synced')
  await rm(cache, { recursive: true })
  await symlink(join(root, 'agents'), cache)
  await assert.rejects(verifyClaudePersonalGuidance(root, ...profiles), /Unexpected personal Claude guidance/)
})

test('certification installs the exact Claude binary on a cache miss and reuses it offline', async t => {
  const root = await mkdtemp(join(tmpdir(), 'ngb-claude-install-'))
  t.after(() => rm(root, { recursive: true, force: true }))
  const version = '1.2.3'
  const matrix = { platform: process.platform, architecture: process.arch, clients: ['claude'] }
  const discovery = { clientVersion: version, settingSources: ['project'], settings: { syncClaudeAiSkills: false } }
  const profiles = { claude: { discovery } }
  const source = { HOME: root, PATH: root }
  const cache = join(root, 'artifacts/certification-tools', `claude-${version}-darwin-arm64`)
  const client = reportedVersion => `#!${process.execPath}
if (process.argv[2] === '--version') console.log('${reportedVersion} (Claude Code)')
else console.log(JSON.stringify({ loggedIn: true, authMethod: 'claude.ai' }))
`
  const installed = join(root, 'claude')
  const download = join(root, 'download')
  const npm = join(root, 'npm')
  await writeFile(installed, client('9.9.9'), { mode: 0o700 })
  await writeFile(npm, `#!${process.execPath}
const assert = require('node:assert/strict')
const fs = require('node:fs')
const path = require('node:path')
const args = process.argv.slice(2)
assert.equal(args[0], 'install')
assert.equal(fs.realpathSync(args[args.indexOf('--prefix') + 1]), process.cwd())
assert.ok(args.includes('--ignore-scripts'))
assert.ok(args.includes('--registry=https://registry.npmjs.org'))
assert.ok(args.includes('@anthropic-ai/claude-code-darwin-arm64@${version}'))
const pkg = path.resolve('node_modules/@anthropic-ai/claude-code-darwin-arm64')
fs.mkdirSync(pkg, { recursive: true })
fs.copyFileSync(${JSON.stringify(download)}, path.join(pkg, 'claude'))
`, { mode: 0o700 })

  await assert.rejects(discoverAgentClients(root, matrix, profiles, { ...source, NGB_AI_CLAUDE_BINARY: installed }),
    /Install the frozen claude/)
  await writeFile(download, client('9.9.9'), { mode: 0o700 })
  await assert.rejects(discoverAgentClients(root, matrix, profiles, source), /required version/)
  assert.deepEqual(await readdir(cache), [])

  await writeFile(download, client(version))
  const clients = await discoverAgentClients(root, matrix, profiles, source)
  assert.equal(clients.claude.executable, await realpath(join(cache, 'claude')))
  assert.equal(clients.claude.version, version)
  await rm(npm)
  assert.deepEqual(await discoverAgentClients(root, matrix, profiles, source), clients)
})
