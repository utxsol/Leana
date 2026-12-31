# Audit evidence

This directory holds what is tracked in Git. Logs of routine runs are not written here.

## Three classes of evidence

| Class | Where | What |
|---|---|---|
| Tracked | `audit/` | The axiom ledger, the historical logs listed below, and for each accepted gate its manifest and archive reference in `audit/gates/` |
| Archived at accepted gates | Two independent stores outside this repository | One bundle per gate and commit, with every log and the paths of `docs/LTCB-AUDIT.md` section 4 inside it |
| Temporary | `${LEANA_EVIDENCE_DIR:-artifacts/evidence}/` | The logs of any routine run. Git ignores them, and the next run may replace them |

This repository is public. Do not commit bundles, and publish them only to private stores.

## Historical logs

These files record earlier runs. They stay as they were, no gate updates them, and they are not
evidence for any later commit:

- `kernel-proofs/*.log`: proof, extraction and self-check transcripts of the Stage 1-4 kernel.
  `negative-controls.log` was recorded by hand and shows that the gate's checks reject a false lemma
  and a smuggled `assume val`.
- `c11-tcb/`: compiler invocations, line counts and self-check transcripts of the extracted C11.
- `qa-evidence/parity/`: the corpus parity table and the `leana-verify` transcript.

`axiom-ledger.md` is a maintained document, not a log.

## Archiving a gate

The tool is `tools/evidence/Leana.Evidence`. `tools/evidence/policy.json` names, for each gate, the
evidence classes it needs, the command behind each class and the outputs that command must leave.
Run everything inside `nix develop`, in a clean checkout of the commit under test:

```sh
evidence() { dotnet run --project tools/evidence/Leana.Evidence -c Release -- "$@"; }
commit=$(git rev-parse HEAD)

# 1. Run every command class of the gate. Command, exit code, times, tools and log digests are recorded.
evidence run --class kernel --commit "$commit"

# 2. Import the independent review: a statement (see below) and the report it names.
evidence attest --class independent-review --statement statement.json --report review.md

# 3. Bundle. This fails with a list of whatever is missing, failed or changed since it was recorded.
evidence collect --gate g1 --commit "$commit" --out artifacts/evidence/collected/g1

# 4. Publish to each store. An existing bundle is never overwritten.
evidence publish --record artifacts/evidence/collected/g1 --stores stores.json --store primary
evidence publish --record artifacts/evidence/collected/g1 --stores stores.json --store backup

# 5. Fetch every copy back, verify it, and write audit/gates/g1/<commit>/ for review and commit.
evidence approve --gate g1 --commit "$commit" --record artifacts/evidence/collected/g1 --stores stores.json
```

Step 5 fails, and writes nothing, if a class is missing or failed, or if any store cannot return an
intact copy. It shows that the evidence is complete and recoverable. Accepting the gate remains the
project owner's decision, and no gate may be tagged before this step has succeeded.

`stores.json` follows `tools/evidence/stores.example.json`. Keep it outside the repository. The tool
refuses two stores at the same location, but it cannot tell whether two directories share a disk:
choose stores that do not fail together.

To recover or re-check an accepted gate later:

```sh
evidence audit --record audit/gates/g1/<commit> --stores stores.json
evidence fetch --record audit/gates/g1/<commit> --stores stores.json --store backup --out g1.tar.gz
evidence verify --record audit/gates/g1/<commit> --bundle g1.tar.gz
```

A review statement looks like this. `report` names the report file, its size and its SHA-256:

```json
{
  "schemaVersion": 1,
  "class": "independent-review",
  "commit": "<full commit SHA>",
  "author": "<reviewer>",
  "signedOn": "2026-12-31",
  "accepted": true,
  "report": { "path": "review.md", "bytes": 1234, "sha256": "<digest>" }
}
```

The `rehearsal` gate exercises these steps without the classes that need other work. The tool never
approves it.
