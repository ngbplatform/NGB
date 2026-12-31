#!/usr/bin/env bash
set -euo pipefail
umask 077

workspace="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$workspace"
profile="${1:-}"
case "$profile" in
  all)
    for item in queries upgrade delivery load stress soak; do
      bash scripts/run-communications.sh "$item"
    done
    exit 0
    ;;
  queries|upgrade|delivery|load|stress|soak) ;;
  *)
    echo "Usage: bash scripts/run-communications.sh <queries|upgrade|delivery|load|stress|soak|all>" >&2
    exit 2
    ;;
esac

for tool in dotnet docker git node; do
  command -v "$tool" >/dev/null || { echo "Missing $tool" >&2; exit 1; }
done
if [[ "$profile" != "upgrade" && "$profile" != "delivery" ]]; then
  command -v k6 >/dev/null || { echo "Missing k6" >&2; exit 1; }
fi

pm="$workspace/ngb-property-management-perf"
host="$pm/CommunicationsHost"
mkdir -p artifacts/communications
output="$(mktemp -d "$workspace/artifacts/communications/$(date -u +%Y%m%dT%H%M%SZ)-$profile-XXXXXX")"
echo "Communications $profile results in $output"
unset NGB_COMMUNICATIONS_K6 NGB_REPORT_AUDIT_DIR NGB_LOOPBACK_TOKEN
{
  echo "profile=$profile"
  echo "utc=$(date -u +%FT%TZ)"
  echo "commit=$(git rev-parse HEAD)"
  echo "dotnet=$(dotnet --version)"
  echo "node=$(node --version)"
  echo "postgres=${NGB_TEST_POSTGRES_IMAGE:-postgres:16}"
  docker info --format 'Docker {{.ServerVersion}} CPUs={{.NCPU}} memory={{.MemTotal}}'
  node -p 'JSON.stringify({cpu: require("os").cpus()[0]?.model, cores: require("os").cpus().length, memory: require("os").totalmem(), workspace: require("./package.json").version})'
  if [[ "$profile" != "upgrade" && "$profile" != "delivery" ]]; then
    k6 version
  fi
  git status --short --untracked-files=normal -- ..
} > "$output/environment.txt"

if [[ "$profile" == "queries" ]]; then
  export NGB_COMMUNICATIONS_K6="$pm/src/tests/communications.ts"
  dotnet test ../NGB.PropertyManagement.Api.IntegrationTests -c Release \
    --filter 'FullyQualifiedName~History_seeks_across_equal_timestamps|FullyQualifiedName~Blocked_prefix_can_be_skipped|FullyQualifiedName~Role_notifications_batch_recipients' \
    --results-directory "$output" --logger 'trx;LogFileName=queries.trx' --logger 'console;verbosity=detailed' \
    2>&1 | tee "$output/queries.log"
  exit 0
fi

if [[ "$profile" != "upgrade" && "$profile" != "delivery" ]]; then
  dotnet build communications/CrmHost -c Release
fi
dotnet build "$host" -c Release
node - "$host/bin/Release/net10.0/CommunicationsHost.deps.json" > "$output/dependencies.json" <<'NODE'
const dependencies = require(process.argv[2]).libraries;
const names = Object.keys(dependencies).filter(name => /^(NGB[.]|Npgsql|Testcontainers|MailKit|Minio)/.test(name));
console.log(JSON.stringify(names.sort(), null, 2));
NODE

cleanup_communications_temp() {
  # The host and its workers have exited. Only remove their empty startup lock.
  local lock="$temp/ngb-testcontainers-docker-startup.lock"
  if [[ -f "$lock" && ! -L "$lock" && ! -s "$lock" ]]; then
    rm -f -- "$lock" || echo "Could not remove $lock" >&2
  fi
  rmdir "$temp" 2>/dev/null || echo "Temporary files remain in $temp" >&2
}

# Use a short private path even when the checkout path exceeds the Unix socket limit.
temp="$(mktemp -d /tmp/ngb-comm-XXXXXX)"
trap cleanup_communications_temp EXIT
export TMPDIR="$temp" NGB_COMMUNICATIONS_TEMP="$temp"
dotnet "$host/bin/Release/net10.0/CommunicationsHost.dll" "$profile" "$output" "$workspace" \
  2>&1 | tee "$output/host.log"
