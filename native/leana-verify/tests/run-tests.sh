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
  expect "no arguments" 8 "usage:"
  expect "three arguments" 8 "usage:" "$work/ok" "$work/ok" "$work/ok"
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

le16() { printf "\\x$(printf %02x $(($1 & 255)))\\x$(printf %02x $(($1 >> 8 & 255)))"; }
le32() { le16 $(($1 & 65535)); le16 $(($1 >> 16 & 65535)); }
le64() { le32 $(($1 & 4294967295)); le32 $(($1 >> 32 & 4294967295)); }
zeros() { head -c "$1" /dev/zero; }

readonly TEXT_ADDRESS=$((1 << 32))
readonly EXIT_INSTRUCTION=149

# pair_certificate <path> <rodata words>: one node, the constants 0, 0, 1, 2 ... split over two
# RODATA_DATA records with another record between them, and three `exit` instructions entered at 1
pair_certificate() {
  local path=$1 words=$2 aux=0 index
  ((words == 0)) || aux=$((words + 7))
  {
    printf 'STUB' && le32 0 && le32 2 && le32 0
    le32 1 && le32 "$aux" && le32 0 && le32 14
    zeros 32
    zeros 16
    if ((words > 0)); then
      le32 $((7 | 1 << 16)) && le32 0
      le32 $((3 | 4 << 16)) && zeros 16
      # The remaining words, the first of which completes the null guard.
      le32 $((7 | (words - 1) << 16))
      for ((index = 1; index < words; index++)); do le32 $((index - 1)); done
    fi
    le32 3 && le32 3 && le32 1 && le32 100 && le32 0 && le32 $((4 * words)) && le64 0
    le64 "$EXIT_INSTRUCTION" && le64 "$EXIT_INSTRUCTION" && le64 "$EXIT_INSTRUCTION"
  } >"$path"
}

# program_header <flags> <offset> <address> <size>
program_header() { le32 1 && le32 "$1" && le64 "$2" && le64 "$3" && le64 "$3" && le64 "$4" && le64 "$4" && le64 8; }

# pair_program <path> <rodata words>: the canonical file for pair_certificate
pair_program() {
  local path=$1 words=$2 segments=1 index
  ((words == 0)) || segments=2
  local first=$((64 + 56 * segments)) size=$((4 * words))
  {
    printf '\x7fELF\x02\x01\x01' && zeros 9
    le16 3 && le16 247 && le32 1 && le64 $((TEXT_ADDRESS + 8)) && le64 64 && le64 0
    le32 3 && le16 64 && le16 56 && le16 "$segments" && zeros 6
    ((words == 0)) || program_header 4 "$first" 0 "$size"
    program_header 1 $((first + size)) "$TEXT_ADDRESS" 24
    if ((words > 0)); then
      le32 0
      for ((index = 1; index < words; index++)); do le32 $((index - 1)); done
    fi
    le64 "$EXIT_INSTRUCTION" && le64 "$EXIT_INSTRUCTION" && le64 "$EXIT_INSTRUCTION"
  } >"$path"
}

copy_pair() {
  cp "$work/two.kcert" "$work/patched.certificate"
  cp "$work/two.so" "$work/patched.program"
}

# patch_half <certificate|program> <offset> <bytes as printf escapes>
patch_half() { printf "$3" | dd of="$work/patched.$1" bs=1 seek="$2" conv=notrunc status=none; }

# expect_patched <certificate|program> <offset> <bytes> <text>: overwrites bytes of one half of the
# two-segment pair and requires exit code 7
expect_patched() {
  copy_pair
  patch_half "$1" "$2" "$3"
  expect "$1 byte $2: $4" 7 "$4" "$work/patched.certificate" "$work/patched.program"
}

test_elf_binding_accepts() {
  pair_certificate "$work/one.kcert" 0 && pair_program "$work/one.so" 0
  pair_certificate "$work/two.kcert" 6 && pair_program "$work/two.so" 6
  expect "one-segment pair" 0 "ELF BINDING:" "$work/one.kcert" "$work/one.so"
  expect "two-segment pair" 0 "ELF BINDING:" "$work/two.kcert" "$work/two.so"
  expect "a bound program is not certified" 0 "not certified" "$work/two.kcert" "$work/two.so"
  expect "each half of one pair with the other" 7 "e_phnum" "$work/one.kcert" "$work/two.so"
  expect "and the other way round" 7 "too short for its headers" "$work/two.kcert" "$work/one.so"
}

test_elf_binding_rejects_programs() {
  expect_patched program 0 '\x7e' "e_ident"
  expect_patched program 7 '\x03' "e_ident"
  expect_patched program 15 '\x01' "e_ident"
  expect_patched program 18 '\x3e' "e_machine"
  expect_patched program 20 '\x02' "e_version"
  expect_patched program 24 '\x00' "e_entry"
  expect_patched program 24 '\x0c' "e_entry"
  expect_patched program 32 '\x48' "program header table"
  expect_patched program 48 '\x02' "e_flags"
  expect_patched program 52 '\x41' "program header table"
  expect_patched program 54 '\x40' "program header table"
  expect_patched program 56 '\x03' "e_phnum"
  expect_patched program 64 '\x02' "not PT_LOAD"
  expect_patched program 68 '\x06' "wrong permissions"
  expect_patched program 72 '\xb8' "contiguous"
  expect_patched program 80 '\x08' "wrong address"
  expect_patched program 88 '\x08' "wrong address"
  expect_patched program 96 '\x08' "segment's size"
  expect_patched program 104 '\x20' "segment's size"
  expect_patched program 120 '\x02' "not PT_LOAD"
  expect_patched program 124 '\x05' "wrong permissions"
  # The certificate gets the same byte, so that only the guard rule is broken.
  copy_pair
  patch_half certificate 115 '\x01'
  patch_half program 183 '\x01'
  expect "nonzero null guard" 7 "null guard" "$work/patched.certificate" "$work/patched.program"
  expect_patched program 184 '\x09' ".rodata differs"
  expect_patched program 199 '\x01' ".rodata differs"
  expect_patched program 200 '\x96' ".text differs"
  expect_patched program 223 '\x01' ".text differs"
  expect_patched program 224 '\x00' "file's length"
}

test_elf_binding_rejects_certificates() {
  local block=$((64 + 16 + 4 * 13))
  expect_patched certificate 8 '\x00' "carries no sBPF program"
  expect_patched certificate 16 '\x02' "do not add up"
  expect_patched certificate "$block" '\x02' "sbpf_version 3"
  expect_patched certificate $((block + 4)) '\x02' "insn_count"
  expect_patched certificate $((block + 4)) '\x00' "insn_count"
  expect_patched certificate $((block + 8)) '\x03' "entrypoint_pc is outside"
  expect_patched certificate $((block + 8)) '\x00' "e_entry"
  expect_patched certificate $((block + 20)) '\x10' "RODATA_DATA"
  expect_patched certificate $((block + 32)) '\x05' ".text differs"
  # The second record claims more words than the pool has left.
  expect_patched certificate $((64 + 16 + 4 * 7 + 2)) '\xff\xff' "RODATA_DATA"
}

test_elf_binding_sizes() {
  local size reason
  for size in 0 63 64 175 176 223; do
    reason="too short for its headers"
    ((size < 176)) || reason="the file's length does not match"
    head -c "$size" "$work/two.so" >"$work/short.so"
    expect "program cut to $size bytes" 7 "$reason" "$work/two.kcert" "$work/short.so"
  done
  truncate -s 16G "$work/short.so"
  expect "sparse 16 GiB program" 7 "the file's length does not match" "$work/two.kcert" "$work/short.so"
  # Below the 16-byte minimum, and a length that is no multiple of 8.
  for size in 2 5; do
    pair_certificate "$work/odd.kcert" "$size" && pair_program "$work/odd.so" "$size"
    expect ".rodata of $size words" 7 "shorter than 16 bytes" "$work/odd.kcert" "$work/odd.so"
  done
}

# The certificate's verdict comes first, and a file that cannot be read is no verdict on the pair.
test_elf_binding_precedence() {
  stub_file "$work/bad" 00000108
  expect "kernel status before binding" 1 "0x0108" "$work/bad" "$work/none.so"
  expect "missing program" 8 "No such file" "$work/two.kcert" "$work/none.so"
  expect "directory as program" 8 "not a regular file" "$work/two.kcert" "$work"
  stub_file "$work/ok" 00000000
  expect "certificate without a header" 7 "has no header" "$work/ok" "$work/two.so"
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
test_elf_binding_accepts
test_elf_binding_rejects_programs
test_elf_binding_rejects_certificates
test_elf_binding_sizes
test_elf_binding_precedence

echo "$(basename "$tool"): $passed passed, $failed failed (stub kernel; no certificate was verified)"
[[ $failed -eq 0 ]]
