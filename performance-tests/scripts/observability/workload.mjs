// The benchmark supplies explicit disposable credentials for every profile.
import { runDiagnostic } from '../diagnostics/run.mjs';

process.umask(0o077);
const [profile, envFile, databaseFile, dataset, directory] = process.argv.slice(2);
process.exitCode = await runDiagnostic({
  profile,
  'env-file': envFile,
  'database-env-file': databaseFile,
  'dataset-id': dataset,
}, { directory });
