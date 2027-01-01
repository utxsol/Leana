#!/usr/bin/env bash
# Run every corpus fixture with the exact manifest status and its exit class. Sanitizer output on
# either stream, abnormal termination or deadline expiry invalidates a preceding normal verdict.
# Production evaluates every row; LEANA_CORPUS_FAIL_FAST=1 is reserved for the fault-injection test.
# usage: run-corpus.sh [--short-scratch] <tool with the extracted kernel>
set -euo pipefail
scratch_option=false
if [[ ${1:-} == --short-scratch ]]; then
  scratch_option=true
  shift
fi
[[ $# -eq 1 && -x $1 ]] || { echo "usage: $0 [--short-scratch] <tool>" >&2; exit 2; }
tool=$(realpath "$1")
here=$(cd "$(dirname "$0")" && pwd)
root=$(realpath "$here/../../..")
readonly seconds=${LEANA_CORPUS_TIMEOUT_SECONDS:-60}
manifest=$root/corpus/manifest.tsv
[[ -f $manifest && -r $manifest && -s $manifest ]] || {
  echo "missing, empty or unreadable corpus manifest: $manifest" >&2
  exit 2
}
[[ $seconds =~ ^[1-9][0-9]*$ ]] || { echo "invalid corpus timeout: $seconds" >&2; exit 2; }
work=$(mktemp -d)
trap 'rm -rf "$work"' 0
export ASAN_OPTIONS=detect_leaks=1:halt_on_error=1
export UBSAN_OPTIONS=halt_on_error=1:print_stacktrace=1
unset LSAN_OPTIONS
passed=0
failed=0

# Every valid manifest exit is 0..5. Large exits and shell signal exits are always failures, even
# if a reported status would otherwise match a rejection. Timeout's expiry must likewise outrank
# an earlier status. Sanitizer reporting is checked first, including its suppressed-exit case.
judge() {
  local id=$1 want=$2 expected_exit=$((16#${2#0x} >> 8)) actual_exit=0 reported reason=''
  shift 2
  if timeout --kill-after=5 "$seconds" \
    "$tool" "$root/corpus/fixtures/$id.kcert" "$@" </dev/null \
    >"$work/stdout" 2>"$work/stderr"; then
    actual_exit=0
  else
    actual_exit=$?
  fi
  reported=$(awk '/^0x[0-9A-F]{4} [A-Z][A-Z0-9_]*($| )/ { print $1; exit }' "$work/stderr")
  if [[ -z $reported ]] && grep -q '^0x0000 OK_VERIFIED: Stages 1 to 4 passed\.$' "$work/stdout"; then
    reported=0x0000
  fi
  if grep -qiE 'sanitizer|runtime error:' "$work/stdout" "$work/stderr"; then
    reason="sanitizer report (exit $actual_exit)"
  elif [[ $actual_exit -eq 124 ]]; then
    reason="timed out after $seconds s"
  elif [[ $actual_exit -gt 5 ]]; then
    reason="abnormal termination (exit $actual_exit), tool reported ${reported:-no status}"
  elif [[ $reported != "$want" || $actual_exit -ne $expected_exit ]]; then
    reason="manifest $want (exit $expected_exit), tool reported ${reported:-no status} (exit $actual_exit)"
  fi
  if [[ -z $reason ]]; then
    passed=$((passed + 1))
  else
    failed=$((failed + 1))
    echo "FAIL $id: $reason" >&2
  fi
}

# Host rows have no certificate. In the real library route, each short-scratch row is also tested
# with the actual kernel scratch requirement less one word, against the separate expected status.
while IFS=$'\t' read -r id kind expected masked _ || [[ -n ${id:-} ]]; do
  case "$kind" in
    kind | host) ;;
    kcert) judge "$id" "$expected" ;;
    kcert-short-scratch) judge "$id" "$masked" ;;
    *) echo "unknown fixture kind '$kind'" >&2; exit 2 ;;
  esac
  if [[ $kind == kcert-short-scratch && $scratch_option == true ]]; then
    judge "$id" "$expected" short-scratch
  fi
  [[ ${LEANA_CORPUS_FAIL_FAST:-0} != 1 || $failed -eq 0 ]] || break
done < "$manifest"
echo "$(basename "$tool") corpus: $passed passed, $failed failed (extracted C11 kernel, Stages 1 to 4)"
# A run that evaluated no certificates must never succeed.
[[ $failed -eq 0 && $passed -gt 0 ]]
