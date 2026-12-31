namespace Leana.Evidence

open System

/// One tool of the pinned toolchain, as found on PATH when a gate ran.
type ToolRecord =
    { Name: string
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

type Manifest =
    { SchemaVersion: int
      Gate: string
      Commit: string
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
      ManifestSha256: string
      Bundle: FileDigest
      Copies: StoredCopy list }

module Schema =

    [<Literal>]
    let Version = 1

    [<Literal>]
    let BundleFormat = "ustar+gzip"

    /// The provenance manifest of LTCB-AUDIT section 4, inside the bundle.
    [<Literal>]
    let ManifestEntry = "audit/repro-manifest.json"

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

    let requireVersion (name: string) (version: int) : Result<unit, EvidenceError> =
        Check.require (version = Version) (InvalidDocument(name, $"unsupported schema version {version}"))
