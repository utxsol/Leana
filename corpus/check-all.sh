#!/usr/bin/env bash
# Runs every check of the wire codec, the corpus, the firewall, the parity suite, the LRAT
# certificate route, LLIR, both code generators and leana-verify, and fails on the first problem.
# Works from a clean checkout; the only requirement is Nix.
#
# The kernel is the extracted artifact of Agent 1's verified F* modules: the corpus is compared
# against its verdict on all three execution paths (in-process F# extraction, C11 behind the
# bridge, standalone leana-verify), which is the Stage 1-4 parity result of LSEC-QA section 2.
# The extraction itself is a build artifact in artifacts/. This script reuses it only while the
# digests of the kernel sources, the pinned F* and the extracted files still match its stamp, and
# otherwise extracts again from an empty cache, so nothing builds against stale kernel output.
# Logs go to $LEANA_EVIDENCE_DIR (default artifacts/evidence), never to the tracked audit/ tree.
set -euo pipefail

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
cd "$root"

if [[ -z ${IN_NIX_SHELL:-} ]]; then
  exec nix develop --no-warn-dirty "$root" -c bash "${BASH_SOURCE[0]}"
fi

readonly GENERATOR=corpus/generator
readonly TESTS=(host/Leana.Wire.Tests host/Leana.KernelBridge.Tests host/Leana.LratCertificate.Tests
  host/Leana.LLIR.Tests host/Leana.Codegen.SBPF.Tests host/Leana.Codegen.X64.Tests)
evidence=${LEANA_EVIDENCE_DIR:-artifacts/evidence}
[[ $evidence == /* ]] || evidence=$root/$evidence
export LEANA_EVIDENCE_DIR=$evidence
readonly test_logs=$evidence/qa-evidence/tests
readonly verify_log=$evidence/c11-tcb/leana-verify-check.log
mkdir -p "$test_logs" "$(dirname "$verify_log")"

step() { printf '\n== %s\n' "$1"; }

if ! make -s -C kernel extraction-current; then
  step "Extract the verified kernel (F* proofs, then the Custard C and F# drops)"
  make -C kernel clean
  make -C kernel extraction
fi

step "Restore from the committed lock files"
for project in "$GENERATOR" "${TESTS[@]}"; do
  dotnet restore "$project" --locked-mode
done

step "Build with warnings as errors"
for project in "$GENERATOR" "${TESTS[@]}"; do
  dotnet build "$project" -c Release --no-restore --no-incremental -m:2 --nologo
done

step "Regenerate the corpus and compare it with the committed files"
dotnet run --project "$GENERATOR" -c Release --no-build -- check corpus

step "Codec, corpus vs the extracted kernels, firewall, parity and bridge tests"
for project in "${TESTS[@]}"; do
  dotnet test "$project" -c Release --no-build --nologo --logger "console;verbosity=normal" \
    | tee "$test_logs/$(basename "$project").log"
done

step "leana-verify with the extracted kernel, plain and under ASan and UBSan, on the whole corpus"
make -C native/leana-verify clean
make -C native/leana-verify check 2>&1 | tee "$verify_log"

step "All checks passed"
