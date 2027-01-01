#!/usr/bin/env bash
# Checks what the kernel Makefile puts into its proof and extraction logs: all output of fstar.exe,
# and none of the messages that Nix prints while it opens the dev shell, since those name the
# checkout and vary between runs. Uses stand-ins for nix and fstar.exe, so it takes no proof time.
set -euo pipefail

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)
scratch=$(mktemp -d)
trap 'rm -rf "$scratch"' EXIT
mkdir -p "$scratch/bin" "$scratch/tree/artifacts/kernel/c"
cp -r "$root/kernel" "$root/nix" "$root/flake.nix" "$root/flake.lock" "$scratch/tree/"

cat > "$scratch/bin/nix" <<'NIX'
#!/usr/bin/env bash
echo "waiting for another Nix process to finish fetching input 'git+file:///checkout'" >&2
while [[ $1 != -c ]]; do shift; done
shift
exec "$@"
NIX
cat > "$scratch/bin/fstar.exe" <<'FSTAR'
#!/usr/bin/env bash
echo "F* standard output"
echo "F* standard error" >&2
exit "${FSTAR_EXIT:-0}"
FSTAR
chmod +x "$scratch/bin/nix" "$scratch/bin/fstar.exe"

extract() {
  PATH="$scratch/bin:$PATH" LEANA_EVIDENCE_DIR="$scratch/evidence" \
    make -C "$scratch/tree/kernel" extraction > "$scratch/make.log" 2>&1
}
extract || { cat "$scratch/make.log"; exit 1; }
grep -q "waiting for another Nix process" "$scratch/make.log"
printf 'F* standard output\nF* standard error\n' > "$scratch/expected"
count=0
for log in "$scratch"/evidence/kernel-proofs/*.log; do
  cmp "$scratch/expected" "$log"
  count=$((count + 1))
done
modules=$(find "$scratch/tree/kernel" -maxdepth 1 -name '*.fst' | wc -l)
[[ $count -eq $((modules + 2)) ]] || { echo "FAIL: $count logs for $modules modules"; exit 1; }

if FSTAR_EXIT=1 extract; then
  echo "FAIL: a failing fstar.exe did not fail make"
  exit 1
fi
echo "kernel logs: $count logs hold exactly the F* output, and a failing F* fails the gate"
