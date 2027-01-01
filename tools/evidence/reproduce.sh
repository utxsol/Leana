#!/usr/bin/env bash
# Builds the kernel extraction and the C11 verifier twice, in two fresh clones of HEAD at different
# paths and with empty proof caches, and fails unless every produced file has the same digest.
# This shows reproducibility on one host. The two-host attestation of LTCB-AUDIT section 4 also
# needs the digests of a run on a second machine.
# Run it inside the pinned toolchain; the digests go to $LEANA_EVIDENCE_DIR/reproducibility/.
set -euo pipefail

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)
evidence=${LEANA_EVIDENCE_DIR:-artifacts/evidence}
[[ $evidence == /* ]] || evidence=$root/$evidence
readonly output=$evidence/reproducibility
scratch=$(mktemp -d)
trap 'rm -rf "$scratch"' EXIT
mkdir -p "$output"

# Prints the digests of one independent build; its build log goes to the evidence directory.
build() {
  local clone=$scratch/$1/leana
  local log=$output/$1.log
  git clone --quiet --no-local "$root" "$clone"
  git -C "$clone" checkout --quiet --detach "$(git -C "$root" rev-parse HEAD)"
  make -C "$clone/kernel" extraction LEANA_EVIDENCE_DIR="$scratch/$1/evidence" > "$log" 2>&1
  make -C "$clone/native/leana-verify" leana-verify kernel-library >> "$log" 2>&1
  (cd "$clone" && find artifacts/kernel/c artifacts/kernel/fsharp native/leana-verify/obj \
    -maxdepth 1 -type f -print0 | LC_ALL=C sort -z | xargs -0 sha256sum)
}

build first > "$output/first.sha256"
build second-build > "$output/second.sha256"
cmp "$output/first.sha256" "$output/second.sha256"
{
  echo "commit $(git -C "$root" rev-parse HEAD)"
  echo "two clean builds on one host gave these identical digests"
  cat "$output/first.sha256"
} > "$output/digests.txt"
cat "$output/digests.txt"
