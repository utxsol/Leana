#!/usr/bin/env bash
# Tests of the command-line tool around the kernel: arguments, file reading, exit codes and messages.
# The kernel is tests/stub_kernel.c, so a pass here says nothing about certificate checking.
#
# usage: run-tests.sh <leana-verify binary built with the stub kernel>
set -euo pipefail

tool=$(realpath "$1")
here=$(cd "$(dirname "$0")" && pwd)
repository=$(realpath "$here/../../..")
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

readonly MAX_BYTES=42991680
passed=0
failed=0

fail() {
  echo "FAIL: $1" >&2
  failed=$((failed + 1))
}

# expect <name> <exit code> <text that stdout and stderr together must contain> [arguments...]
expect() {
  local name=$1 want_exit=$2 want_text=$3 got_exit=0
  shift 3
  timeout 60 "$tool" "$@" >"$work/output" 2>&1 || got_exit=$?
  if [[ $got_exit -ne $want_exit ]]; then
    fail "$name: exit $got_exit, expected $want_exit: $(head -c 400 "$work/output")"
  elif ! grep -qF -- "$want_text" "$work/output"; then
    fail "$name: output lacks '$want_text': $(head -c 400 "$work/output")"
  else
    passed=$((passed + 1))
  fi
}

# stub_file <path> <8 hex digits>: asks the stub kernel for this status word
stub_file() {
  local hex=$2
  printf "STUB\\x${hex:6:2}\\x${hex:4:2}\\x${hex:2:2}\\x${hex:0:2}" >"$1"
}

test_every_registered_status() {
  local code name count=0
  while IFS=$'\t' read -r code name; do
    stub_file "$work/status" "0000$code"
    if [[ $code == 0000 ]]; then
      expect "status $code" 0 "0x0000 $name: Stages 1 to 4 passed" "$work/status"
    else
      expect "status $code" "$((10#${code:1:1}))" "0x$code $name" "$work/status"
    fi
    count=$((count + 1))
  done < <(sed -nE 's/^\| 0x(0[0-5][0-9]{2}) \| (OK_[A-Z0-9_]+|ERR_[A-Z0-9_]+) \|.*/\1\t\2/p' \
    "$repository/docs/.kcert.md")
  [[ $count -eq 42 ]] || fail "expected 42 kernel codes in .kcert.md, found $count"
}

test_success_wording() {
  stub_file "$work/ok" 00000000
  expect "success names the stages that did not run" 0 "NOT CHECKED: Stage 5" "$work/ok"
  expect "success names Stage 6" 0 "Stage 6 (sBPF sandbox" "$work/ok"
  local got_exit=0
  "$tool" "$work/ok" >/dev/full 2>"$work/output" || got_exit=$?
  [[ $got_exit -eq 8 ]] || fail "unwritable stdout: exit $got_exit, expected 8"
}

test_unregistered_status() {
  local word
  for word in 00000001 00000060 00000109 00000409 00000601 00000602 00000999 00010000 00010101 FFFFFFFF; do
    stub_file "$work/odd" "$word"
    expect "kernel word $word" 9 "there is no verdict" "$work/odd"
  done
}

test_arguments() {
  stub_file "$work/ok" 00000000
  cp "$work/ok" "$work/program.so"
  expect "no arguments" 8 "usage:"
  expect "certificate and .so" 8 "ELF binding is Phase 2" "$work/ok" "$work/program.so"
  expect "certificate and missing .so" 8 "ELF binding is Phase 2" "$work/ok" "$work/none.so"
  expect ".so alone" 8 "ELF binding is Phase 2" "$work/program.so"
  expect "two certificates" 8 "usage:" "$work/ok" "$work/ok"
}

test_unreadable_files() {
  expect "missing file" 8 "No such file" "$work/none"
  expect "directory" 8 "not a regular file" "$work"
  mkfifo "$work/fifo"
  expect "fifo" 8 "not a regular file" "$work/fifo"
  expect "device" 8 "not a regular file" /dev/zero
  if [[ $(id -u) -ne 0 ]]; then
    stub_file "$work/locked" 00000000
    chmod 000 "$work/locked"
    expect "unreadable file" 8 "Permission denied" "$work/locked"
  fi
}

test_sizes() {
  : >"$work/empty"
  expect "empty file reaches the kernel" 9 "0x0999" "$work/empty"
  local size
  for size in 8 63 64 65 "$MAX_BYTES" $((MAX_BYTES + 1)) $((MAX_BYTES + 5)) $((MAX_BYTES * 100)); do
    stub_file "$work/sized" 00000105
    truncate -s "$size" "$work/sized"
    expect "file of $size bytes" 1 "0x0105 ERR_HDR_LENGTH_MISMATCH" "$work/sized"
  done
}

# Largest counts everywhere: the scratch request must be passed on, not trusted blindly.
test_hostile_counts() {
  stub_file "$work/counts" 00000106
  truncate -s 16 "$work/counts"
  printf '\xFF%.0s' {1..16} >>"$work/counts"
  truncate -s 64 "$work/counts"
  expect "counts of FFFFFFFF" 1 "0x0106 ERR_HDR_CAPACITY_EXCEEDED" "$work/counts"
}

test_scratch_request_above_the_limit() {
  stub_file "$work/greedy" 00000000
  truncate -s 16 "$work/greedy"
  printf 'GRDY' >>"$work/greedy"
  truncate -s 64 "$work/greedy"
  expect "scratch request above the limit" 9 "asked for 16777217 scratch words" "$work/greedy"
}

# Only reading is tested: the stub gives no verdict for a real certificate.
test_corpus_is_readable() {
  local file count=0
  for file in "$repository"/corpus/fixtures/*.kcert; do
    expect "reads $(basename "$file")" 9 "0x0999" "$file"
    count=$((count + 1))
  done
  [[ $count -gt 0 ]] || fail "no corpus fixtures found"
}

test_every_registered_status
test_success_wording
test_unregistered_status
test_arguments
test_unreadable_files
test_sizes
test_hostile_counts
test_scratch_request_above_the_limit
test_corpus_is_readable

echo "$(basename "$tool"): $passed passed, $failed failed (stub kernel; no certificate was verified)"
[[ $failed -eq 0 ]]
