#!/usr/bin/env bash
# Runs every check of the wire codec, the corpus, the firewall and leana-verify, and fails on the first
# problem. Works from a clean checkout; the only requirement is Nix.
#
# No extracted kernel takes part yet. The corpus is compared with a reference checker, and the bridge
# and the tool are tested against stand-in kernels. This is not a parity result.
set -euo pipefail

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
cd "$root"

if [[ -z ${IN_NIX_SHELL:-} ]]; then
  exec nix develop "$root" -c bash "${BASH_SOURCE[0]}"
fi

readonly GENERATOR=corpus/generator
readonly TESTS=(host/Leana.Wire.Tests host/Leana.KernelBridge.Tests)

step() { printf '\n== %s\n' "$1"; }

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

step "Codec, corpus vs reference checker, firewall and bridge tests"
for project in "${TESTS[@]}"; do
  dotnet test "$project" -c Release --no-build --nologo
done

step "leana-verify with a stub kernel, plain and under ASan and UBSan"
make -C native/leana-verify clean
make -C native/leana-verify check

step "All checks passed"
