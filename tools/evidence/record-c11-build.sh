#!/usr/bin/env bash
# Run the audited C11 builds as their commands really are, with relative paths in their transcript.
set -euo pipefail
[[ $# -eq 1 && -d $1 ]] || { echo "usage: $0 <repository root>" >&2; exit 2; }
root=$(realpath "$1")
cd "$root/artifacts/kernel/c"
mkdir -p build/audit
kernel=../../artifacts/kernel/c/kernel.c
native=../../../native/leana-verify
common=(-std=c11 -Wall -Wextra -Werror -I.)
sanitized=(-fsanitize=address,undefined -fno-sanitize-recover=all)
{ set -x
  clang "${common[@]}" -O1 ../../../kernel/selfcheck/selfcheck.c kernel.c -o build/audit/selfcheck
  clang "${common[@]}" "${sanitized[@]}" ../../../kernel/selfcheck/selfcheck.c kernel.c \
    -o build/audit/selfcheck-asan
  make --no-print-directory -B -C "$native" OUT=../../artifacts/kernel/c/build/audit \
    KERNEL_SOURCES="$kernel" leana-verify leana-verify-sanitized kernel-library kernel-corpus-sanitized
} 2>&1 | tee build/build.log
