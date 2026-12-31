# Working in Leana

Leana is a proof assistant and sBPF/x86-64 compiler: a verified F*/Pulse kernel, extracted to C11 and F#, with an untrusted F# host around it. Rules for one area live in its own `AGENTS.md` (`kernel/`, `host/`, `native/leana-verify/`).

## Authority
- The specs in `docs/*.md`, including the hidden `docs/.kcert.md`, are frozen (`v1.0.2-frozen`) and read-only. If code and spec disagree, the code is wrong. If a spec looks wrong or unclear, stop on that point and ask; changes go through the contract-change process.
- Cite a spec by file and section (`docs/LLIR.md` section 5). Do not paste it into prompts, briefs, comments or reports, except the minimal quotation required when reporting spec ambiguity or requesting a contract decision.
- Gates in `docs/L3-PBO.md` and `docs/LSEC-QA.md` are hard stops. Never weaken, skip or delete a check to pass one.
- Stages 5 and 6 are not implemented. Say "accepted at Stages 1-4", never "certified" or "verified program".

## Where to look

| Question | Read |
|---|---|
| Phases, deliverables, gate definitions | `docs/L3-PBO.md` |
| Certificate bytes, status codes, exit codes, stage order | `docs/.kcert.md` |
| Core calculus, linearity, bit-blasting | `docs/LCTT.md` |
| Linear IR and lowering rules | `docs/LLIR.md` |
| sBPF instructions, syscalls, compute units | `docs/LSBPF.md` |
| sBPF ELF layout and account ABI | `docs/LELF-ABI.md` |
| x86-64 instructions, frames, object files | `docs/LX64-ABI.md` |
| Required tests per gate | `docs/LSEC-QA.md` |
| Trust boundary and audit package | `docs/LTCB-AUDIT.md` |

## Reading
- Find the symbol or heading first (`git grep -n`), then read only that range. For a spec, list headings with `grep -n '^[0-9]*\. '` and read one section.
- Scope every diff: `git diff --stat` first, then `git diff <base>...<head> -- <paths>`.
- Do not read these in routine work: `docs/*.html`, `docs/assets/`, the generated part of `README.md`, `artifacts/`, lock files, `corpus/fixtures/`, and historical transcripts and logs under `audit/`. Open one only when the task is about that file.

## Running
- Everything runs in the pinned toolchain: `nix develop -c <command>`. No Python in anything we write or build with.
- Keep the whole output and report the summary:
  `mkdir -p "${LEANA_EVIDENCE_DIR:-artifacts/evidence}/logs"`; then run `bash -c 'set -o pipefail; nix develop -c <command> 2>&1 | tee "${LEANA_EVIDENCE_DIR:-artifacts/evidence}/logs/<name>.log" | tail -n 20'`.
  Report the exit code, counts, failing lines and log path. Never drop output that was not saved.
- Judge by exit code, not by text. F* can print `Verified module` for a module that failed.
- Routine runs must not change tracked files. `git status --porcelain` is empty after every gate.

## Delegating
- Give each agent one branch and worktree, an exclusive list of files, spec pointers, and the checks it must pass. Give it only the tools its task needs; reviewers get read-only work.
- Whoever wrote a change does not review it.
- Finish with a completion packet of at most 60 lines, tied to a pushed commit SHA: scoped `--stat`, acceptance matrix (requirement, evidence, result), commands with exit codes and log paths, contract questions, and what is incomplete. A claim about any other commit is not evidence.
- Delete a merged branch and its worktree right away (`git branch -d`, never `-D`).
