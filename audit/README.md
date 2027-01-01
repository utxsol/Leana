# Audit evidence

This directory holds what is tracked in Git. Logs of routine runs are not written here.

## Three classes of evidence

| Class | Where | What |
|---|---|---|
| Tracked | `audit/` | The axiom ledger, the historical logs listed below, and for each accepted gate its manifest and archive reference in `audit/gates/` |
| Archived at accepted gates | The private repository `utxsol/leana-evidence` and `/srv/leana-evidence` on the VPS | One bundle per gate, commit and revision, with every log and the paths of `docs/LTCB-AUDIT.md` section 4 inside it |
| Temporary | `${LEANA_EVIDENCE_DIR:-artifacts/evidence}/` | The logs of any routine run. Git ignores them, and the next run may replace them |

This repository is public. It tracks manifests, digests, validations and approvals, never bundles or bulky transcripts.

## Historical logs

These files record earlier runs. They stay as they were, no gate updates them, and they are not
evidence for any later commit:

- `kernel-proofs/*.log`: proof, extraction and self-check transcripts of the Stage 1-4 kernel.
  `negative-controls.log` was recorded by hand and shows that the gate's checks reject a false lemma
  and a smuggled `assume val`.
- `c11-tcb/`: compiler invocations, line counts and self-check transcripts of the extracted C11.
- `qa-evidence/parity/`: the corpus parity table and the `leana-verify` transcript.

`axiom-ledger.md` is a maintained document, not a log.

## Names in the bundle

Custard writes the extracted C11 sources as `kernel.c` and `kernel.h`. The bundle holds them as
`audit/c11-tcb/kernel.c` and `audit/c11-tcb/kernel.h`, and `manifest.json` records each under that
path with its size and SHA-256. They keep these names, at release too. `libleana_kernel.so` is the
name of the shared library.

## Archiving a gate

The tool is `tools/evidence/Leana.Evidence`; run it without arguments for its options.
`tools/evidence/policy.json` names, for each gate, the evidence classes it needs, the command behind
each class and the outputs that command must leave. It also names the stores that must hold the
evidence, and any allowance for the scan below. `tools/evidence/stores.json` says where they are.

### Which requirements count

Accepting evidence never takes its requirements from the commit under test. `upload`, `validate`,
`record-approval`, `publish` and `approve` fetch `main` from the clone's `origin` remote and use the
`policy.json` and `stores.json` found there, whatever the working tree says. They require that:

- the evidence's commit is on that branch's first-parent history: a state `main` itself has been at,
  not merely a commit that a merge brought along. Grafts, replacement refs and commit graphs of the
  clone are ignored, and a shallow clone is refused;
- at least two stores are required, among them a directory and a GitHub release repository;
- the specs, pinned inputs, tracked files and toolchain that the manifest states are the ones derived
  again from the git objects of that commit and tag, and from the run records;
- `validate`, `record-approval`, `publish` and `approve` run in a clean checkout of a commit on that
  history;
- `approve` runs inside the commit's dev shell, where the tools are the ones the runs recorded.

So merge first, then run the gate on the merge commit, or fast-forward `main` to the tested commit.
The commits of a branch merged with a merge commit do not count, and neither does anything after a
squash or a rebase. Advance `main` only by merge commits made on it, or by fast-forwarding commits
built on its tip: fast-forwarding to a branch that merged `main` into itself moves earlier states,
and the evidence accepted at them, off the first-parent history. An accepted `archive.json` keeps the
commit of the branch whose requirements it met, and `audit` judges it by those.

A bundle is identified by gate, full source commit and revision, for example `g1-<commit>-r1`. It is
first a *candidate*, then *accepted*. Nothing ever replaces it: a correction is a higher revision
whose manifest names the revision and digest it corrects, and why. Every accepting command refuses a
revision above 1 that names no earlier one, or one that no required store holds with that digest, so
the earlier revision must have been uploaded.

Work inside `nix develop`, in a clean checkout of the commit under test. For `run`, both the checkout
and `TMPDIR` must **not be below a home directory**: the gates' own output names both (build and test
logs print full paths), logs are bundled as they are, and the scan rejects home directories. `collect`
then fails after the gates have run, so check before starting. The accepting commands work anywhere.

The tree counts as clean only by the tracked `.gitignore` files. A file that the clone's or the
account's own exclude lists would hide still makes it dirty.

Records name no local path. A filesystem store appears in them as a digest of its directory;
`stores.json` at the record's `trustedCommit` says where that is.

```sh
evidence() { dotnet run --project tools/evidence/Leana.Evidence -c Release -- "$@"; }
commit=$(git rev-parse HEAD)
record=artifacts/evidence/collected/g1-r1

# 1. Run every command class of the gate. Command, exit code, times, tools and log digests are recorded.
evidence run --class kernel --commit "$commit"

# 2. Import the independent code review: a statement (see below) and the report it names.
evidence attest --class independent-review --statement statement.json --report review.md

# 3. Bundle and scan. This fails and lists whatever is missing, failed, changed or sensitive.
evidence collect --gate g1 --commit "$commit" --revision 1 --out "$record"

# 4. Upload a candidate to each store (`github` is a draft release, `vps` a candidates/ directory).
evidence upload --record "$record" --store github

# 5. An independent reviewer fetches and checks each copy; the result is recorded.
evidence validate --record "$record" --store github --reviewer NAME

# 6. Record the project owner's approval and where it was given.
evidence record-approval --record "$record" --by NAME --reference TEXT

# 7. Publish each candidate. From here on it is accepted and immutable.
evidence publish --record "$record" --store github

# 8. Check everything again and write audit/gates/g1/<commit>/r1/ for review and commit.
evidence approve --record "$record"
```

Steps 4, 5 and 7 are repeated for each store. The approval can be recorded only once every required
store has a passing validation, and publishing needs both. Step 8 fails, and writes nothing, unless every required store returns an
intact copy that is accepted and immutable. No gate may be tagged before it has succeeded.

A failed validation stays on record. Collect a new revision with
`--revision 2 --corrects <earlier record> --reason TEXT`.

`audit` repeats every check of step 8 for a record in `audit/gates/`. `fetch --stores FILE` recovers
the copy in one store of any configuration, and `verify` checks a recovered bundle offline.

A code review statement looks like this. `report` names the report file, its size and its SHA-256:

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

The `rehearsal` gate exercises these steps without the classes that need other work. The stores in
`stores.json` refuse it, and the tool never approves it.

## What a run record proves

Run records and attestations are **not authenticated**. They are files written on the collecting
machine, and they do not prove that a command ran or who signed a report. `collect` and the accepting
commands reject records that cannot be true (other commands or tools than the policy's, times before
the commit or out of order, empty logs, reports or required outputs), but someone who controls that
machine can write a plausible one. The independent validation and the owner's approval are what stand
against this. Every manifest states it in `runRecordTrust`.

## Scan for sensitive data

Bundles, manifests and every record written to `audit/gates/` are scanned for credentials (in headers,
URLs, assignments and options), private keys, email and IP addresses, home directories, and the name of
the user and machine. An IPv6 address counts only in the blocks that hosts use, so that paths and list
patterns such as `a::b` pass. A finding stops the operation and is reported by file, line and rule, never with its text.
Remove the cause and run the gate again; logs are not redacted. An exception for a harmless text is a
reviewed entry with a reason under `scanAllowances` in `policy.json`.

The scan knows patterns, not meaning. It lowers the risk of a leak and does not rule one out. It
knows the user and machine names only on the machine it runs on, so collect where the gate ran. It
reads a compressed or encoded file inside a bundle as bytes and does not open it.

## What immutability does not cover

- An administrator of the GitHub account can still delete a release, or the whole repository.
- Root on the VPS can clear the immutable attribute and then change or delete a file.
- The attribute protects the file, not its place: whoever may write a directory above it can rename
  that directory, which makes the copy look missing.
- The names of reviewers and approvers are recorded, not authenticated.
- The trusted branch is whatever the `origin` remote of the clone holds, and the tool is whatever was
  built in that clone. Whoever controls the clone or the remote controls what is accepted, so accept
  from a fresh clone of the real repository.
- Uploads to GitHub are locked against each other only on one machine, through a file in the
  `lockDirectory` of `stores.json`; only the account that created that file can use it again. Drafts
  made at the same time from two machines share a tag; the tool then refuses both until one is removed
  by hand.
- `validate` and `record-approval` refuse a name or reference that contains the account or host name of
  the machine they run on.

The tool cannot prevent these. `approve` and `audit` detect a missing or altered copy in either store,
and the bundle can then be recovered from the other one. Run `audit` before relying on old evidence.

Another store, such as an off-site one, needs an implementation of `IEvidenceStore` or an entry in
`stores.json`, and its name under `requiredStores` in `policy.json`, both merged to `main`. Records
accepted earlier keep their requirements.
