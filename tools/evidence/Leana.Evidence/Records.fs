namespace Leana.Evidence

open System

/// One tool of the pinned toolchain, as found on PATH when a gate ran.
type ToolRecord =
    { Name: string
      /// Stable command name, never a host-specific resolved location.
      Executable: string
      Sha256: string
      Version: string }

/// Written by `run` while the command executes; never by hand.
type RunRecord =
    { SchemaVersion: int
      Class: string
      Commit: string
      Command: string list
      ExitCode: int
      StartedAt: DateTimeOffset
      FinishedAt: DateTimeOffset
      Toolchain: ToolRecord list
      Stdout: FileDigest
      Stderr: FileDigest
      Outputs: FileDigest list }

/// A statement by a person or an independent reviewer. It names the digest of the report it
/// stands for, so the report cannot be exchanged afterwards.
type Attestation =
    { SchemaVersion: int
      Class: string
      Commit: string
      Author: string
      SignedOn: DateOnly
      Accepted: bool
      Report: FileDigest }

type SpecRevision =
    { Tag: string
      TagCommit: string
      Files: FileDigest list }

/// The earlier revision that a corrected bundle supersedes. The earlier one stays where it is.
type Correction =
    { Revision: int
      BundleSha256: string
      Reason: string }

type Manifest =
    { SchemaVersion: int
      Gate: string
      Commit: string
      Revision: int
      Corrects: Correction option
      /// What the run records can and cannot show; always `Schema.RunRecordTrust`.
      RunRecordTrust: string
      BundleFormat: string
      Policy: FileDigest
      Specs: SpecRevision
      Pins: FileDigest list
      Toolchain: ToolRecord list
      RequiredClasses: string list
      Runs: RunRecord list
      Attestations: Attestation list
      Files: FileDigest list }

type StoredCopy = { Store: string; Location: string }

/// Tracked beside the manifest: which bundle belongs to it, and which stores hold a checked copy.
type ArchiveReference =
    { SchemaVersion: int
      Gate: string
      Commit: string
      Revision: int
      ManifestSha256: string
      Bundle: FileDigest
      Copies: StoredCopy list
      /// Set by the acceptance: the commit of the trusted branch whose requirements it applied.
      TrustedCommit: string option }

/// What an independent reviewer found after fetching one store's copy. The bundle digest is that of
/// the fetched copy, so a failed validation shows what the store returned.
type StoreValidation =
    { SchemaVersion: int
      Reviewer: string
      Store: string
      Location: string
      Gate: string
      Commit: string
      Revision: int
      BundleSha256: string
      ManifestSha256: string
      ToolCommit: string
      ValidatedAt: DateTimeOffset
      Passed: bool
      Detail: string }

/// The project owner's decision; the reference says where it was given.
type UserApproval =
    { SchemaVersion: int
      Gate: string
      Commit: string
      Revision: int
      BundleSha256: string
      ManifestSha256: string
      ApprovedBy: string
      ApprovedOn: DateOnly
      Reference: string }

module Schema =

    [<Literal>]
    let Version = 1

    [<Literal>]
    let FirstRevision = 1

    /// Revision 1 corrects nothing; a higher one names an earlier revision, its bundle and why.
    let namesItsCorrection (revision: int) (corrects: Correction option) : bool =
        match corrects with
        | None -> revision = FirstRevision
        | Some correction ->
            correction.Revision >= FirstRevision
            && revision > correction.Revision
            && not (System.String.IsNullOrWhiteSpace correction.BundleSha256)
            && not (System.String.IsNullOrWhiteSpace correction.Reason)

    [<Literal>]
    let CorrectionRule =
        "revision 1 corrects nothing; a higher one must name an earlier revision, its bundle and a reason"

    [<Literal>]
    let BundleFormat = "ustar+gzip"

    [<Literal>]
    let RunRecordTrust =
        "Run records are written by the collecting machine and are not authenticated: they do not prove that a command ran."

    /// The provenance manifest of LTCB-AUDIT section 4, inside the bundle.
    [<Literal>]
    let ManifestEntry = "audit/repro-manifest.json"

    [<Literal>]
    let PolicyEntry = "audit/policy.json"

    [<Literal>]
    let SpecsEntry = "audit/specs/"

    [<Literal>]
    let ToolchainEntry = "audit/toolchain/"

    [<Literal>]
    let RunFile = "run.json"

    [<Literal>]
    let AttestationFile = "attestation.json"

    [<Literal>]
    let StdoutFile = "stdout.log"

    [<Literal>]
    let StderrFile = "stderr.log"

    [<Literal>]
    let OutputsDirectory = "outputs"

    let classEntry (evidenceClass: string) (file: string) : string = $"audit/runs/{evidenceClass}/{file}"

    let specEntry (path: string) : string = SpecsEntry + Array.last (path.Split '/')
    let pinEntry (path: string) : string = ToolchainEntry + path

    /// The one name of a bundle, in every store and in every file name.
    let identity (gate: string) (commit: string) (revision: int) : string = $"{gate}-{commit}-r{revision}"

    let requireVersion (name: string) (version: int) : Result<unit, EvidenceError> =
        Check.require (version = Version) (InvalidDocument(name, $"unsupported schema version {version}"))
