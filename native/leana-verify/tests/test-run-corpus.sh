#!/usr/bin/env bash
# Full faithful controls, then wrong verdicts, exits, sanitizer reports, abort and deadlines.
# Only the fault cases opt into fail-fast; the real runner always checks every manifest row.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
root=$(realpath "$here/../../..")
export STANDIN_MANIFEST="$root/corpus/manifest.tsv"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
ulimit -c 0

# The plain helper supplies a real crash; the separately compiled leak helper has to keep the
# lost allocation at -O0 for LSan. Nix's wrapper re-enables fortify for -O0, which its glibc
# rejects as a warning under -Werror. Disable fortify in this standalone test helper, before its
# first system header; the real driver/library keep their hardened, explicit -O1 sanitizer flags.
export STANDIN_FAULT_HELPER="$work/fault-helper"
cat >"$work/fault-helper.c" <<'C_HELPER'
#include <stdlib.h>
int main(void) { abort(); }
C_HELPER
clang -std=c11 -Wall -Wextra -Werror "$work/fault-helper.c" -o "$STANDIN_FAULT_HELPER"
export STANDIN_LEAK_HELPER="$work/leak-helper"
cat >"$work/leak-helper.c" <<'C_HELPER'
#ifdef _FORTIFY_SOURCE
#undef _FORTIFY_SOURCE
#endif
#define _FORTIFY_SOURCE 0
#include <stdio.h>
#include <stdlib.h>
int main(void)
{
    puts("0x0101 ERR_STAND_IN");
    fflush(stdout);
    (void)malloc(39);
    return 0;
}
C_HELPER
clang -std=c11 -Wall -Wextra -Werror -O0 -g -fno-omit-frame-pointer \
  -fsanitize=address,undefined -fno-sanitize-recover=all \
  "$work/leak-helper.c" -o "$STANDIN_LEAK_HELPER"

busy="$work/busy"
cat >"$busy" <<'BUSY'
#!/usr/bin/env bash
# This genuine busy loop tests the deadline, not an unavailable stdin channel.
while :; do :; done
BUSY
chmod +x "$busy"

tool="$work/stand-in"
cat >"$tool" <<'TOOL'
#!/usr/bin/env bash
set -euo pipefail
id=$(basename "$1" .kcert)
row=$(awk -F '\t' -v id="$id" '$1 == id { print $2, $3, $4 }' "$STANDIN_MANIFEST")
read -r kind expected masked <<<"$row"
[[ $kind == kcert-short-scratch && ${2:-} != short-scratch ]] && expected=$masked
code=$((16#${expected#0x} >> 8))
mode=${STANDIN_MODE:-faithful}
if [[ $mode == unknown-status ]]; then
  echo '0x7777 ERR_UNKNOWN' >&2
elif [[ $mode != no-status ]]; then
  if [[ $code -eq 0 ]]; then
    echo '0x0000 OK_VERIFIED: Stages 1 to 4 passed.'
  else
    printf '0x%04X ERR_STAND_IN\n' "$((16#${expected#0x}))" >&2
  fi
fi
case $mode in
  faithful | addresssanitizer-report) ;;
  *) [[ $id == "$STANDIN_FAULT_ON" ]] || exit "$code" ;;
esac
case $mode in
  undefined-report) echo 'kernel.c:1:1: runtime error: signed integer overflow' >&2 ;;
  addresssanitizer-report | late-sanitizer) echo '==1==ERROR: AddressSanitizer: heap-buffer-overflow' >&2 ;;
  late-leak)
    # This environment belongs to the leak command, not the surrounding corpus test.
    if [[ ${STANDIN_LSAN_ZERO:-0} == 1 ]]; then
      export LSAN_OPTIONS=exitcode=0
    fi
    exec "$STANDIN_LEAK_HELPER"
    ;;
  abort) exec "$STANDIN_FAULT_HELPER" abort ;;
  fail-after-accept) exit 1 ;;
  accepted-exit) exit 0 ;;
  wrong-exit | unknown-status | accepted-nonzero) exit 9 ;;
  hang) exec sleep 30 ;;
esac
exit "$code"
TOOL
chmod +x "$tool"

certificates=$(awk -F '\t' 'NR > 1 && $2 != "host" { n++ } END { print n + 0 }' "$STANDIN_MANIFEST")
short=$(awk -F '\t' '$2 == "kcert-short-scratch" { n++ } END { print n + 0 }' "$STANDIN_MANIFEST")
first_accept=$(awk -F '\t' 'NR > 1 && $2 == "kcert" { print $1; exit }' "$STANDIN_MANIFEST")
first_reject=$(awk -F '\t' 'NR > 1 && $2 == "kcert" && $3 != "0x0000" { print $1; exit }' "$STANDIN_MANIFEST")
before=$(awk -F '\t' -v stop="$first_reject" 'NR > 1 && $2 != "host" { if ($1 == stop) exit; n++ } END { print n + 0 }' "$STANDIN_MANIFEST")
failures=0
checks=0
expect() {
  local mode=$1 id=$2 result=$3 passed=$4 failed=$5 text=$6 status=0 observed=pass
  shift 6
  if [[ ${LEANA_CORPUS_SELFTEST_MODE:-full} == negative ]]; then
    [[ $mode != faithful && $mode != hang && $mode != busy-loop ]] || return 0
  fi
  checks=$((checks + 1))
  local seconds=1
  if [[ $mode == abort ]]; then
    # Nested signals reach the platform crash handler; do not misreport this genuine abort as a deadline.
    seconds=5
  fi
  STANDIN_MODE=$mode STANDIN_FAULT_ON=$id LEANA_CORPUS_TIMEOUT_SECONDS=$seconds \
    LEANA_CORPUS_FAIL_FAST=${FAIL_FAST:-0} bash "$here/run-corpus.sh" "$@" "$work/target" \
    >"$work/output" 2>&1 || status=$?
  [[ $status -ne 0 ]] && observed=fail
  if [[ $observed != "$result" ]] ||
    ! grep -qF "corpus: $passed passed, $failed failed" "$work/output" ||
    ! grep -qF -- "$text" "$work/output"; then
    echo "FAIL: $mode (exit $status), wanted $result, $passed/$failed, '$text'" >&2
    tail -n 4 "$work/output" >&2
    failures=$((failures + 1))
  fi
}
ln -sf "$tool" "$work/target"
expect faithful "$first_accept" pass "$certificates" 0 corpus:
expect faithful "$first_accept" pass "$((certificates + short))" 0 corpus: --short-scratch
export FAIL_FAST=1
expect fail-after-accept "$first_accept" fail 0 1 '0x0000 (exit 1)'
expect accepted-nonzero "$first_accept" fail 0 1 '(exit 9)'
expect accepted-exit "$first_reject" fail "$before" 1 '(exit 0)'
expect wrong-exit "$first_reject" fail "$before" 1 '(exit 9)'
expect unknown-status "$first_accept" fail 0 1 '0x7777'
expect no-status "$first_accept" fail 0 1 'no status'
expect late-sanitizer "$first_reject" fail "$before" 1 'sanitizer report (exit 1)'
expect addresssanitizer-report "$first_accept" fail 0 1 'sanitizer report'
expect undefined-report "$first_accept" fail 0 1 'sanitizer report'
expect late-leak "$first_reject" fail "$before" 1 'sanitizer report (exit 1)'
expect abort "$first_accept" fail 0 1 'abnormal termination'
expect hang "$first_accept" fail 0 1 'timed out'
ln -sf "$busy" "$work/target"
expect busy-loop "$first_accept" fail 0 1 'timed out'
ln -sf "$tool" "$work/target"
STANDIN_LSAN_ZERO=1 expect late-leak "$first_reject" fail "$before" 1 \
  'sanitizer report (exit 0)'
unset FAIL_FAST
# Production's default reaches the end after any failure.
expect accepted-exit "$first_reject" fail "$((certificates - 1))" 1 '0x0101 (exit 0)'
[[ $failures -eq 0 ]] || exit 1
printf 'run-corpus.sh: all %d %s checks passed\n' "$checks" "${LEANA_CORPUS_SELFTEST_MODE:-full}"
