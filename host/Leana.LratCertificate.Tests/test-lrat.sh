#!/usr/bin/env bash
# Routes real CaDiCaL refutations through the Wire codec into both extracted kernels.
# Run it from anywhere, inside the pinned toolchain:
#   nix develop -c bash host/Leana.LratCertificate.Tests/test-lrat.sh
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$root"

if [[ ! -f artifacts/kernel/c/kernel.c || ! -f artifacts/kernel/fsharp/kernel.fs ]]; then
  make -C kernel extraction
fi

dotnet test host/Leana.LratCertificate.Tests --configuration Release --maxcpucount:2 \
  -p:RestoreLockedMode=true \
  --blame-hang-timeout 2m --blame-hang-dump-type none \
  -- RunConfiguration.TreatNoTestsAsError=true
