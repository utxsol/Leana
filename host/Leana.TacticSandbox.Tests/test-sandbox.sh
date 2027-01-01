#!/usr/bin/env bash
# Builds and tests the tactic contracts, the sandbox with its red-team suite, and the solver adapter.
# Run it from anywhere, inside the pinned toolchain:
#   nix develop -c bash host/Leana.TacticSandbox.Tests/test-sandbox.sh
# Logs go to $LEANA_EVIDENCE_DIR (default artifacts/evidence).
set -euo pipefail

host_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$host_dir"

evidence=${LEANA_EVIDENCE_DIR:-artifacts/evidence}
[[ $evidence == /* ]] || evidence=$host_dir/../$evidence
readonly logs=$evidence/qa-evidence/sandbox
mkdir -p "$logs"

for project in Leana.TacticContracts.Tests Leana.TacticSandbox.Tests Leana.Solvers.Tests; do
  dotnet test "$project" --configuration Release --maxcpucount:2 \
    -p:RestoreLockedMode=true \
    --blame-hang-timeout 2m --blame-hang-dump-type none \
    --logger "console;verbosity=normal" \
    -- RunConfiguration.TreatNoTestsAsError=true \
    | tee "$logs/$project.log"
done
