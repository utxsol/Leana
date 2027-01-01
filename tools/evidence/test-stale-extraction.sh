#!/usr/bin/env bash
# Checks that `make -C kernel extraction-current`, which corpus/check-all.sh relies on, notices every
# way an extracted kernel can be stale. Works on a scratch copy; run it after an extraction, inside
# the pinned toolchain.
set -euo pipefail

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)
scratch=$(mktemp -d)
trap 'rm -rf "$scratch"' EXIT

restore() {
  rm -rf "${scratch:?}/tree"
  mkdir -p "$scratch/tree/artifacts"
  cp -r "$root/kernel" "$root/nix" "$root/flake.nix" "$root/flake.lock" "$scratch/tree/"
  cp -r "$root/artifacts/kernel" "$scratch/tree/artifacts/"
}

is_current() { make -s -C "$scratch/tree/kernel" extraction-current; }

expect_stale() {
  if is_current 2> /dev/null; then
    echo "FAIL: still current after: $1"
    exit 1
  fi
  echo "stale as expected: $1"
}

restore
is_current
echo "current: unchanged tree"

for file in kernel/Leana.Types.fst kernel/Makefile flake.nix flake.lock nix/fstar.nix \
  artifacts/kernel/c/kernel.c artifacts/kernel/fsharp/kernel.fs; do
  restore
  echo "# changed" >> "$scratch/tree/$file"
  expect_stale "$file changed"
done

for file in artifacts/kernel/c/kernel.h artifacts/kernel/extraction.sha256 kernel/Leana.Types.fst; do
  restore
  rm "$scratch/tree/$file"
  expect_stale "$file removed"
done

restore
echo "module Leana.New" > "$scratch/tree/kernel/Leana.New.fst"
expect_stale "a kernel module added"
