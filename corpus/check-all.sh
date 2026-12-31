#!/usr/bin/env bash
# Runs every check of the wire codec, the corpus, the firewall, the parity suite, the LRAT
# certificate route, LLIR, both code generators and leana-verify, and fails on the first problem.
# Works from a clean checkout; the only requirement is Nix.
#
# The kernel is the extracted artifact of Agent 1's verified F* modules: the corpus is compared
# against its verdict on all three execution paths (in-process F# extraction, C11 behind the
# bridge, standalone leana-verify), which is the Stage 1-4 parity result of LSEC-QA section 2.
# The extraction itself is a build artifact, produced on demand by the kernel gate in artifacts/:
# this script guarantees it exists before anything consumes it, so a fresh clone can never build
# against stale or missing kernel output.
set -euo pipefail

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
cd "$root"

if [[ -z ${IN_NIX_SHELL:-} ]]; then
  exec nix develop --no-warn-dirty "$root" -c bash "${BASH_SOURCE[0]}"
fi

readonly GENERATOR=corpus/generator
readonly TESTS=(host/Leana.Wire.Tests host/Leana.KernelBridge.Tests host/Leana.LratCertificate.Tests
  host/Leana.LLIR.Tests host/Leana.Codegen.SBPF.Tests host/Leana.Codegen.X64.Tests)
readonly KERNEL_ARTIFACTS=(
  artifacts/kernel/c/kernel.c
  artifacts/kernel/c/kernel.h
  artifacts/kernel/fsharp/FStarCustard.fs
  artifacts/kernel/fsharp/kernel.fs
)

needs_extraction() {
  for file in "${KERNEL_ARTIFACTS[@]}"; do
    [[ -f "$file" ]] || return 0
  done
  return 1
}

step() { printf '\n== %s\n' "$1"; }

if needs_extraction; then
  step "Extract the verified kernel (F* proofs, then the Custard C and F# drops)"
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
  dotnet test "$project" -c Release --no-build --nologo
done

step "leana-verify with the extracted kernel, plain and under ASan and UBSan, on the whole corpus"
make -C native/leana-verify clean
make -C native/leana-verify check

step "All checks passed"
