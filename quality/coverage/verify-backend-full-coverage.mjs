#!/usr/bin/env node

import { readFile, writeFile } from 'node:fs/promises'
import { join, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'
import { discoverCoverageProjects, main } from '../../packaging/templates/content/infrastructure/ngb/coverage.mjs'

export {
  classifyCoverageExclusion,
  classifyCoverageProject,
  evaluateCoverage,
  mergeCoverage,
  parseCobertura,
} from '../../packaging/templates/content/infrastructure/ngb/coverage.mjs'

if (process.argv[1] && fileURLToPath(import.meta.url) === resolve(process.argv[1])) {
  if (process.argv[2] === '--prepare') {
    await prepareCoverage(process.cwd(), resolve(process.argv[3]), resolve(process.argv[4]))
  } else {
    await main()
  }
}

export async function prepareCoverage(repositoryRoot, solution, directory) {
  const inventory = discoverCoverageProjects(repositoryRoot, solution)
  const assemblies = inventory.productionAssemblies
  for (const name of assemblies) {
    if (!name || !/^[A-Za-z_][A-Za-z0-9_.-]*$/u.test(name)) {
      throw new Error(`Unsupported assembly name in the coverage inventory: ${name}`)
    }
  }

  // Replace the standalone collector defaults with the same production list used by ReportGenerator.
  const settings = await readFile(join(import.meta.dirname, 'backend-full-coverage.runsettings'), 'utf8')
  const defaults = /<Include>[^<]*<\/Include>\s*<Exclude>[^<]*<\/Exclude>/u
  if (!defaults.test(settings)) throw new Error('Missing Coverlet assembly filters in the backend run settings.')

  const include = assemblies.map(name => `[${name}]*`).join(',')
  const filters = assemblies.map(name => `+${name}`).join(';')
  const runSettings = settings.replace(defaults, `<Include>${include}</Include>`)
  await writeFile(join(directory, 'backend.runsettings'), runSettings)
  await writeFile(join(directory, 'assembly-filters.txt'), `${filters}\n`)
  await writeFile(join(directory, 'test-projects.txt'), `${inventory.testProjects.join('\n')}\n`)
  return inventory
}
