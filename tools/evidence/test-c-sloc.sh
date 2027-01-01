#!/usr/bin/env bash
# Checks the C11 line counter, exact policy-selected source coverage and combined build logging.
set -euo pipefail

root=$(cd "$(dirname "${BASH_SOURCE}")/../.." && pwd)
here=$root/tools/evidence
scratch=$(mktemp -d)
trap 'rm -rf "$scratch"' EXIT

# The number at the end of a line says how many non-comment lines it and those above contain.
cat > "$scratch/sample.c" <<'SAMPLE'
/* A block comment
   whose second line starts with no asterisk,
 * and whose third does. */
#include <stdio.h> /* 1 */

// A line comment. 1
   // An indented one, continued \
   onto this line. 1
int f(int *out) /* 2 */
{ /* 3 */
    *out = 1; /* a line starting with an asterisk is code: 4 */
    /* before */ int x = '"'; /* 5 */
    const char *s = "/* not a comment"; /* 6 */
    const char *t = "\" // nor this"; /* 7 */
    x = x /* 8
    */ + 1; /* 9 */
    return x; /* 10 */
} /* 11 */
SAMPLE

count=$(awk -f "$here/c-sloc.awk" "$scratch/sample.c")
[[ $count == 11 ]] || { echo "FAIL: counted $count lines of code, expected 11" >&2; exit 1; }
: > "$scratch/empty.h"
count=$(awk -f "$here/c-sloc.awk" "$scratch/empty.h")
[[ $count == 0 ]] || { echo "FAIL: counted $count lines in an empty file" >&2; exit 1; }

# The tracked source policy keeps repository-relative names below audit/c11-tcb/; its generated
# output paths map to artifacts/kernel/c/. Exercise all those rules against this scratch tree.
mkdir -p "$scratch/tree/artifacts/kernel/c/build" "$scratch/tree/native/leana-verify" \
  "$scratch/tree/tools/evidence" "$scratch/bin"
cp -R "$root/native/leana-verify/src" "$scratch/tree/native/leana-verify/"
cp "$here/c-sloc.awk" "$scratch/tree/tools/evidence/"
printf 'int kernel(void) { return 0; }\n' > "$scratch/tree/artifacts/kernel/c/kernel.c"
printf '/* Only a comment must not count. */\n' > "$scratch/tree/artifacts/kernel/c/kernel.h"
printf 'int freshly_packaged(void); /* one line */\n' \
  > "$scratch/tree/native/leana-verify/src/freshly_packaged.h"
git -C "$scratch/tree" init -q
git -C "$scratch/tree" add native/leana-verify/src
git -C "$scratch/tree" ls-files -- native/leana-verify/src | awk '/\.[ch]$/' \
  > "$scratch/packaged"
awk -F\" '/^        "c11-tcb\/kernel\.[ch]"/ {
    name=$2; sub("^c11-tcb/", "", name); print "artifacts/kernel/c/" name
  }' "$here/policy.json" >> "$scratch/packaged"
sort -u -o "$scratch/packaged" "$scratch/packaged"
make --no-print-directory -f "$root/kernel/Makefile" -C "$scratch/tree" \
  ROOT="$scratch/tree" count-c11-sloc
sloc=$scratch/tree/artifacts/kernel/c/build/sloc.txt
awk '{ path=$1; sub(":$", "", path); print path }' "$sloc" | sort > "$scratch/counted"
cmp "$scratch/packaged" "$scratch/counted" || {
  echo "FAIL: the audit needs exactly one SLOC entry per packaged C11 source/header" >&2
  exit 1
}
while read -r path; do
  count=$(awk -f "$here/c-sloc.awk" "$scratch/tree/$path")
  [[ $(grep -cFx "$path: $count" "$sloc") == 1 ]] || {
    echo "FAIL: incorrect SLOC for $path" >&2
    exit 1
  }
done < "$scratch/packaged"

# Exercise the real compiler recipe with both streams and an injected failure. Only these external
# tools are stand-ins, so this test does not need F* or a long build. Outputs remain in scratch.
mkdir -p "$scratch/tree/artifacts/kernel/c/build/audit"
cat > "$scratch/bin/clang" <<'CLANG'
#!/usr/bin/env bash
printf 'compiler stdout\n'
printf 'compiler diagnostic\n' >&2
exit "${COMPILER_EXIT:-0}"
CLANG
cat > "$scratch/bin/make" <<'MAKE'
#!/usr/bin/env bash
printf 'nested build command\n'
MAKE
chmod +x "$scratch/bin/clang" "$scratch/bin/make"
PATH="$scratch/bin:$PATH" bash "$here/record-c11-build.sh" "$scratch/tree" \
  > "$scratch/recording" 2>&1
for output in 'compiler stdout' 'compiler diagnostic' 'nested build command'; do
  grep -qF "$output" "$scratch/recording"
done
[[ $(grep -c '^+ clang ' "$scratch/recording") == 2 ]]
[[ $(grep -c '^+ make ' "$scratch/recording") == 1 ]]
if grep -Eq '/home/|/Users/|/tmp/' "$scratch/recording"; then
  echo "FAIL: the C11 build transcript exposes a checkout path" >&2
  exit 1
fi
if COMPILER_EXIT=1 PATH="$scratch/bin:$PATH" bash "$here/record-c11-build.sh" "$scratch/tree" \
  > "$scratch/recording-failure" 2>&1; then
  echo "FAIL: tee hid a compiler failure" >&2
  exit 1
fi
grep -q 'compiler diagnostic' "$scratch/recording-failure"
grep -q 'compiler diagnostic' "$scratch/tree/artifacts/kernel/c/build/build.log"
grep -q 'kernel-corpus-sanitized' "$scratch/recording"

echo 'C11 audit: SLOC covers every packaged C/H file; compiler failure survives tee'
