import assert from 'node:assert/strict'
import { execFile } from 'node:child_process'
import { lstat, mkdir, mkdtemp, readFile, readdir, realpath, rename, rm } from 'node:fs/promises'
import { homedir } from 'node:os'
import { delimiter, join } from 'node:path'
import { promisify } from 'node:util'
import { digest } from '../../packaging/templates/content/infrastructure/ngb/kit-contracts.mjs'

const exec = promisify(execFile)

export async function codexSkillSetting(skillsRoot, ...profiles) {
  for (const profile of profiles) {
    assert.equal(profile.bundledSkillsEnabled, false, `Disable bundled Codex skills in ${profile.id}.`)
  }

  const entries = await readdir(skillsRoot, { withFileTypes: true }).catch(error => {
    if (error.code !== 'ENOENT') throw error
    return []
  })
  for (const entry of entries) {
    // The pinned CLI manages .system and may refresh it between attempts.
    if (entry.name === '.system' && entry.isDirectory()) continue
    assert.ok(entry.name === 'codex-primary-runtime' && entry.isDirectory(),
      `Unexpected personal Codex skill source: ${entry.name}.`)
    assert.deepEqual(await readdir(join(skillsRoot, entry.name)), [], 'Unexpected personal Codex runtime skills.')
  }
  return 'skills.bundled.enabled=false'
}

export async function verifyClaudePersonalGuidance(claudeRoot, ...profiles) {
  for (const profile of profiles) {
    assert.deepEqual(profile.settingSources, ['project'], `Expected only project settings in ${profile.id}.`)
    assert.equal(profile.settings.syncClaudeAiSkills, false, `Disable synced Claude skills in ${profile.id}.`)
  }
  for (const name of ['CLAUDE.md', 'skills', 'commands', 'agents']) {
    const path = join(claudeRoot, name)
    const details = await lstat(path).catch(error => {
      if (error.code !== 'ENOENT') throw error
    })
    if (!details) continue
    assert.ok(details.isDirectory(), `Unexpected personal Claude guidance at ${path}.`)
    for (const entry of await readdir(path, { withFileTypes: true })) {
      // Claude keeps account-synced skills and their trash under the personal skills directory.
      const cache = name === 'skills' && entry.isDirectory() && ['synced', '.trash'].includes(entry.name)
      assert.ok(cache, `Unexpected personal Claude guidance at ${join(path, entry.name)}.`)
    }
  }
}

async function reportsVersion(executable, expected, env) {
  const { stdout } = await exec(executable, ['--version'], { env, timeout: 15000, maxBuffer: 1024 * 1024 })
  return stdout.trim() === expected
}

async function installClaude(directory, version, env) {
  const packageName = '@anthropic-ai/claude-code-darwin-arm64'
  await mkdir(directory, { recursive: true })
  const stage = await mkdtemp(join(directory, 'install-'))
  try {
    console.log(`Preparing isolated Claude Code ${version} for certification...`)
    await exec('npm', [
      'install', '--prefix', stage, '--registry=https://registry.npmjs.org',
      '--ignore-scripts', '--no-audit', '--no-fund', '--no-save', `${packageName}@${version}`,
    ], { cwd: stage, env, timeout: 300000 })
    const binary = join(stage, 'node_modules', packageName, 'claude')
    assert.ok(await reportsVersion(binary, `${version} (Claude Code)`, env),
      `Downloaded Claude Code does not report the required version ${version}.`)
    const executable = join(directory, 'claude')
    await rename(binary, executable)
    return await realpath(executable)
  } finally {
    await rm(stage, { recursive: true, force: true })
  }
}

function clientEnvironment(source) {
  const env = Object.fromEntries(['HOME', 'USER', 'LOGNAME', 'PATH', 'TMPDIR', 'LANG', 'LC_ALL', 'TERM']
    .filter(name => source[name] !== undefined).map(name => [name, source[name]]))
  env.DISABLE_AUTOUPDATER = '1'
  return env
}

export async function discoverAgentClients(repository, matrix, profiles, source = process.env, { authenticate = true } = {}) {
  assert.equal(process.platform, matrix.platform, 'Live agent evaluations require the declared macOS terminal environment.')
  assert.equal(process.arch, matrix.architecture)
  const env = clientEnvironment(source)
  const home = env.HOME ?? homedir()
  const clients = {}
  for (const client of matrix.clients) {
    const version = (profiles[client].discovery ?? profiles[client].review).clientVersion
    for (const profile of Object.values(profiles[client])) assert.equal(profile.clientVersion, version)
    if (client === 'codex') {
      await codexSkillSetting(join(home, '.codex/skills'), ...Object.values(profiles.codex))
    } else if (client === 'claude') {
      const { review, ...evaluations } = profiles.claude
      await verifyClaudePersonalGuidance(join(home, '.claude'), ...Object.values(evaluations))
    }
    const override = source[`NGB_AI_${client.toUpperCase()}_BINARY`]
    const cache = join(repository, 'artifacts/certification-tools', `${client}-${version}-darwin-arm64`)
    const candidates = override ? [override] : [
      ...source.PATH?.split(delimiter).map(path => join(path, client)) ?? [],
      join(home, '.local/bin', client),
    ]
    if (!override && client === 'codex') {
      candidates.unshift(join(cache, 'node_modules/@openai/codex-darwin-arm64/vendor/aarch64-apple-darwin/bin/codex'))
    }
    if (!override && client === 'claude') {
      candidates.unshift(join(cache, 'claude'))
      candidates.push(join(home, '.local/share/claude/versions', version))
      const root = join(home, 'Library/Application Support/Claude/claude-code', version)
      const entries = await readdir(root, { withFileTypes: true }).catch(error => {
        if (error.code !== 'ENOENT') throw error
        return []
      })
      for (const entry of entries.filter(entry => entry.isDirectory())) {
        candidates.push(join(root, entry.name, 'claude.app/Contents/MacOS/claude'))
      }
    }
    const expected = client === 'codex' ? `codex-cli ${version}` : `${version} (Claude Code)`
    let executable
    for (const path of candidates) {
      try {
        const resolved = await realpath(path)
        if (!await reportsVersion(resolved, expected, env)) continue
        executable = resolved
        break
      } catch (error) {
        if (override) throw error
      }
    }
    if (!executable && client === 'claude' && !override) executable = await installClaude(cache, version, env)
    assert.ok(executable, `Install the frozen ${client} ${version}, or set NGB_AI_${client.toUpperCase()}_BINARY to that executable.`)
    clients[client] = { executable, version, sha256: digest(await readFile(executable)) }
    if (authenticate) await verifyAgentAccess(client, executable, source)
  }
  return clients
}

export async function verifyAgentAccess(client, executable, source = process.env) {
  const env = clientEnvironment(source)
  const args = client === 'codex' ? ['login', 'status'] : ['auth', 'status']
  let auth
  try {
    auth = await exec(executable, args, { env, timeout: 15000, maxBuffer: 1024 * 1024 })
  } catch {
    throw new Error(`${client} subscription login is unavailable. Run ${client === 'codex' ? 'codex login' : 'claude auth login'} in your terminal, then resume certification.`)
  }
  if (client === 'codex') assert.match(auth.stdout + auth.stderr, /Logged in using ChatGPT/)
  else {
    const status = JSON.parse(auth.stdout)
    assert.ok(status.loggedIn && status.authMethod === 'claude.ai', 'Sign in to Claude Code with the existing subscription.')
  }
}
