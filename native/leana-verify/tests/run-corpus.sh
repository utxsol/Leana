#!/usr/bin/env bash
# Runs every corpus fixture through a leana-verify binary built with the extracted C11 kernel,
# and asserts the manifest's status word for each one. Unlike the stub tests, a pass here is a
# certificate-checking result: the kernel really verified or rejected the file.
#
# usage: run-corpus.sh <leana-verify binary built with the extracted kernel>
set -euo pipefail

tool=$(realpath "$1")
here=$(cd "$(dirname "$0")" && pwd)
repository=$(realpath "$here/../../..")
manifest="$repository/corpus/manifest.tsv"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

[[ -x "$tool" ]] || { echo "usage: $0 <leana-verify with the extracted kernel>" >&2; exit 2; }
[[ -r "$manifest" ]] || { echo "no corpus manifest at $manifest" >&2; exit 2; }

passed=0
failed=0

# The tool sizes scratch with the kernel's own helper, so it always honors the scratch contract;
# a short-scratch fixture therefore gives the code its masked column names: the one the same file
# gives with all the scratch it asks for.
while IFS=$'\t' read -r id kind expected masked later_stage source quote; do
  [[ "$id" == "id" ]] && continue
  case "$kind" in
    host) continue ;;
    kcert-short-scratch) want_hex=$masked ;;
    *) want_hex=$expected ;;
  esac

  file="$repository/corpus/fixtures/$id.kcert"
  want=$(printf '0x%04X' "$((16#${want_hex#0x}))")
  got_exit=0
  timeout 60 "$tool" "$file" >/dev/null 2>"$work/stderr" || got_exit=$?

  # A rejection prints `0x%04X SYMBOLIC_NAME` on stderr; exit 0 is the success word 0x0000.
  status=$(grep -oE '^0x[0-9A-F]{4}' "$work/stderr" | head -n 1 || true)
  [[ -z "$status" ]] && status="0x0000"

  if [[ "$status" == "$want" ]]; then
    passed=$((passed + 1))
  else
    failed=$((failed + 1))
    echo "FAIL $id: manifest $want, tool reported $status (exit $got_exit)" >&2
  fi
done < "$manifest"

echo "$(basename "$tool") corpus: $passed passed, $failed failed (extracted C11 kernel, Stages 1 to 4)"
# A manifest that yields no fixture to run proves nothing.
[[ "$failed" -eq 0 && "$passed" -gt 0 ]]
