import { checkGrafana } from './grafana-checks.mjs'

await checkGrafana(process.argv.slice(2))
