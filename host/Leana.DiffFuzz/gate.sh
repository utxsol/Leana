#!/usr/bin/env bash
# Runs the dual-target acceptance checks. Stages 1-4 only; no program is certified by this gate.
# A missing tool, failed build, failing test or skipped test makes the gate fail loudly.
set -euo pipefail

readonly ROOT=$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)
cd "$ROOT"
# The kernel Makefile calls Nix again, so the setting goes through the environment.
export NIX_CONFIG="${NIX_CONFIG:-}
extra-experimental-features = nix-command flakes"
if [[ -z ${IN_NIX_SHELL:-} ]]; then
    exec nix develop --no-warn-dirty "$ROOT" -c \
        bash "$ROOT/host/Leana.DiffFuzz/gate.sh" "$@"
fi

readonly BASELINE=$(realpath -m "${LEANA_EVIDENCE_DIR:-artifacts/evidence}")
readonly LOGS=$BASELINE/dual-target
# The kernel self-check and Leana.KernelBridge read the extraction from here and nowhere else.
readonly GENERATED=$ROOT/artifacts/kernel
# Everything under BASELINE is collected as evidence, so build trees stay outside it.
readonly BUILD=$ROOT/artifacts/dual-target-build
readonly NATIVE=$BUILD/native
readonly RUNNER=$ROOT/host/Leana.DiffFuzz/runner
readonly CARGO_OUTPUT=$BUILD/cargo-target
readonly ENVIRONMENT=$LOGS/environment
readonly ENGINE_RECORD=$LOGS/engine-results.log
readonly ENGINES=(interpreter jit native-x86-64)
readonly PAIR_PROGRAMS=(trade feed nest pairs_{1..8} region_pairs)
# docs/LSEC-QA.md section 5: the parity matrix takes at least this many differential runs. Only
# distinct inputs are counted.
readonly MINIMUM_UNIQUE_INPUTS=10000
readonly PROJECTS=(
    host/Leana.LLIR.Tests/Leana.LLIR.Tests.fsproj
    host/Leana.Codegen.SBPF.Tests/Leana.Codegen.SBPF.Tests.fsproj
    host/Leana.Codegen.X64.Tests/Leana.Codegen.X64.Tests.fsproj
    host/Leana.Frontend.Tests/Leana.Frontend.Tests.fsproj
    host/Leana.DiffFuzz.Tests/Leana.DiffFuzz.Tests.fsproj
)

mkdir -p "$LOGS" "$BASELINE/logs/kernel-proofs" "$NATIVE" "$CARGO_OUTPUT"
: > "$ENVIRONMENT"
chmod 600 "$ENVIRONMENT"
: > "$ENGINE_RECORD"
export CARGO_BUILD_JOBS=2
# An idle MSBuild worker or compiler server would inherit a gate lock and keep holding it.
export MSBUILDDISABLENODEREUSE=1 UseSharedCompilation=false
: "${LITESVM_SRC:?The pinned toolchain must supply LITESVM_SRC.}"
[[ -f $LITESVM_SRC/crates/litesvm/Cargo.toml ]]

step() {
    printf '\n== %s\n' "$1"
}

# Every command leaves a complete transcript, even when set -e stops the gate.
run() {
    local name=$1
    shift
    printf '%s: ' "$name" | tee -a "$ENVIRONMENT"
    if "$@" > "$LOGS/$name.log" 2>&1 9>&-; then
        printf 'exit 0\n' | tee -a "$ENVIRONMENT"
    else
        local status=$?
        printf 'exit %d\n' "$status" | tee -a "$ENVIRONMENT"
        tail -n 30 "$LOGS/$name.log"
        exit "$status"
    fi
}

count_tests() {
    local project=$1
    local log=$LOGS/test-$project.log
    if ! grep -qE 'Failed: *0, Passed: *[1-9][0-9]*, Skipped: *0, Total: *[1-9][0-9]*' "$log"; then
        printf 'No all-passed, nonzero, zero-skipped test count in %s\n' "$log" >&2
        return 1
    fi
    if grep -qE 'Skipped: *[1-9][0-9]*|No test (matches|is available)|Failed: *[1-9][0-9]*' "$log"; then
        printf 'A failed or skipped test is not a passing result: %s\n' "$log" >&2
        return 1
    fi
}

require_clean_tree() {
    local changed
    changed=$(git -C "$ROOT" status --porcelain=v1 --untracked-files=all)
    if [[ -n $changed ]]; then
        printf 'The working tree is not clean:\n%s\n' "$changed" | tee "$LOGS/dirty-tree.log" >&2
        return 1
    fi
}

# An input is the account bytes given to both targets. One that several runs share counts once.
check_input_count() {
    local count
    count=$(grep $'\t'native-x86-64$'\t' "$ENGINE_RECORD" | cut -f3 | LC_ALL=C sort -u | wc -l)
    printf 'unique inputs: %d, required: %d\n' "$count" "$MINIMUM_UNIQUE_INPUTS"
    [[ $count -ge $MINIMUM_UNIQUE_INPUTS ]]
}

# Fails unless each pair program has at least one result, and as many from every engine.
check_engines() {
    local program engine count expected
    for program in "${PAIR_PROGRAMS[@]}"; do
        expected=
        for engine in "${ENGINES[@]}"; do
            count=$(grep -c "^$program"$'\t'"$engine"$'\t' "$ENGINE_RECORD" || true)
            printf '%s %s %d\n' "$program" "$engine" "$count"
            if [[ $count -eq 0 || $count -ne ${expected:=$count} ]]; then
                printf 'Not every engine ran %s\n' "$program" >&2
                return 1
            fi
        done
    done
    for engine in "${ENGINES[@]}"; do
        printf 'all-programs %s %d\n' "$engine" "$(grep -c $'\t'"$engine"$'\t' "$ENGINE_RECORD")"
    done
}

# The pinned shell does not supply these two, and a missing flock must not read as a running gate.
for tool in git flock; do
    if ! command -v "$tool" > /dev/null; then
        printf 'The gate needs %s on PATH\n' "$tool" >&2
        exit 1
    fi
done
require_clean_tree
# Two gates in one tree would overwrite each other's extraction.
mkdir -p "$ROOT/artifacts"
exec 9> "$ROOT/artifacts/dual-target-gate.lock"
if ! flock -n 9; then
    printf 'Another dual-target gate is running in %s\n' "$ROOT" >&2
    exit 1
fi
# The proofs must start from an empty cache, so no caller can supply one.
CACHE=$(mktemp -d "${TMPDIR:-/tmp}/leana-dual-fstar.XXXXXXXXXX")
readonly CACHE
trap 'rm -rf "$CACHE"' EXIT
rm -rf "$GENERATED"

step 'Fresh F* proof check, scans, extraction and three extraction self-checks'
run kernel-check make -C "$ROOT/kernel" proofs scans extraction selftest \
    CACHE="$CACHE" LOG="$BASELINE/logs/kernel-proofs"

step 'Restore all owned F# projects from committed NuGet locks'
for project in "${PROJECTS[@]}"; do
    name=$(basename "$project" .Tests.fsproj)
    run "restore-$name" dotnet restore "$ROOT/$project" --locked-mode --nologo
done

step 'Build with warnings as errors'
for project in "${PROJECTS[@]}"; do
    name=$(basename "$project" .Tests.fsproj)
    run "build-$name" dotnet build "$ROOT/$project" -c Release --no-restore --no-incremental -m:2 --nologo
done

step 'Build the locked runner against pinned LiteSVM and its Agave 4.3.2 / solana-sbpf 0.23.0'
ln -sfn "$LITESVM_SRC" "$RUNNER/litesvm-src"
run litesvm-locked cargo build --manifest-path "$RUNNER/Cargo.toml" --release --locked \
    --target-dir "$CARGO_OUTPUT"
readonly RUNNER_BIN=$CARGO_OUTPUT/release/leana-litesvm-runner
[[ -x $RUNNER_BIN ]]
run pinned-versions bash -c \
    "cargo tree --manifest-path '$RUNNER/Cargo.toml' --locked --prefix none | grep -E '^solana-sbpf v|^litesvm v|^solana-program-runtime v' | sort -u"
grep -q '^solana-sbpf v0.23.0$' "$LOGS/pinned-versions.log"
grep -q '^solana-program-runtime v4.3.2$' "$LOGS/pinned-versions.log"

step 'Build leana-verify and libleana_kernel.so, plain and with ASan/UBSan, against this fresh C11 extraction'
run verifier-build make -B -C "$ROOT/native/leana-verify" leana-verify leana-verify-sanitized \
    kernel-corpus-sanitized \
    OUT="$NATIVE" KERNEL_SOURCES="$GENERATED/c/kernel.c"
export LEANA_LITESVM_RUNNER=$RUNNER_BIN
export LEANA_VERIFY=$NATIVE/leana-verify
export LEANA_VERIFY_SANITIZED=$NATIVE/leana-verify-sanitized
export LEANA_ENGINE_RECORD=$ENGINE_RECORD

step 'Run the verifier tests normally and sanitized, including the extracted-kernel corpus'
for mode in plain sanitized; do
    tool=$NATIVE/stub-verify
    if [[ $mode == sanitized ]]; then
        tool=$NATIVE/stub-verify-sanitized
    fi
    run "stub-$mode-build" make -B -C "$ROOT/native/leana-verify" "$NATIVE/stub-verify$(if [[ $mode == sanitized ]]; then printf -- -sanitized; fi)" OUT="$NATIVE" KERNEL_SOURCES="$GENERATED/c/kernel.c"
    run "stub-$mode-tests" bash "$ROOT/native/leana-verify/tests/run-tests.sh" "$tool"
    tool=$NATIVE/leana-verify
    if [[ $mode == sanitized ]]; then
        tool=$NATIVE/leana-verify-sanitized
    fi
    run "corpus-$mode" bash "$ROOT/native/leana-verify/tests/run-corpus.sh" "$tool"
    run "corpus-$mode-count" grep -E 'corpus: [1-9][0-9]* passed, 0 failed' "$LOGS/corpus-$mode.log"
done

step 'Test that the corpus check fails, then run the corpus through the sanitized libleana_kernel.so'
run corpus-selftest bash "$ROOT/native/leana-verify/tests/test-run-corpus.sh"
run corpus-library-sanitized bash "$ROOT/native/leana-verify/tests/run-corpus.sh" \
    --short-scratch "$NATIVE/sanitized/kernel-corpus-driver"
run corpus-library-sanitized-count grep -E 'corpus: [1-9][0-9]* passed, 0 failed' \
    "$LOGS/corpus-library-sanitized.log"

step 'Run all LLIR, sBPF, x86-64, frontend and three-engine differential tests with no skips'
for project in "${PROJECTS[@]}"; do
    name=$(basename "$project" .Tests.fsproj)
    run "test-$name" dotnet test "$ROOT/$project" -c Release --no-build --nologo -m:1
    count_tests "$name"
done

step 'Confirm that every pair-return program ran on the interpreter, the JIT and native x86-64'
run engine-record check_engines
run differential-inputs check_input_count

step 'Confirm that the gate left the working tree clean'
require_clean_tree
printf 'Dual-target Stage 1-4 checks passed; Stage 5/6 were not checked. Logs: %s\n' "$LOGS"
