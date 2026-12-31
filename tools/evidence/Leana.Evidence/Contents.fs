/// What the bundle of one commit must hold. Collection builds it, and approval derives it again
/// from the commit's git objects and the run records, so neither trusts a manifest or a working tree.
module Leana.Evidence.Contents

open System
open System.IO
open System.Threading

/// One file of a bundle: what it must be, and where its content comes from when it is packed.
type Item =
    { Digest: FileDigest
      Content: Bundle.Content }

/// The part of a bundle that the commit and its frozen specs determine.
type Committed =
    { Specs: SpecRevision
      Pins: FileDigest list
      Items: Item list }

/// Where the committed files and the frozen specs are read from.
type Source =
    { Root: string
      Commit: string
      /// A ref of the spec tag; an approval uses the one of the trusted remote.
      SpecRef: string }

[<Literal>]
let private RegularModePrefix = "100"

[<Literal>]
let private LinkMode = "120000"

/// A blob of the commit, with its content.
type private Read = { Path: string; Bytes: byte[] }

let private item (entry: string) (bytes: byte[]) : Item =
    { Digest = Files.digestBytes entry bytes
      Content = Bundle.FromBytes bytes }

let private fileFault (blob: Git.Blob) : string option =
    if blob.Mode = LinkMode then
        Some $"'{blob.Path}' is or has a symbolic link"
    elif not (blob.Mode.StartsWith(RegularModePrefix, StringComparison.Ordinal)) then
        Some $"'{blob.Path}' is not a regular file"
    elif not (Files.isSafeRelativePath blob.Path) then
        Some $"'{blob.Path}' is not a safe relative path"
    else
        None

let private readBlobs
    (source: Source)
    (blobs: Git.Blob list)
    (cancel: CancellationToken)
    : TaskResult<Read list> =
    taskResult {
        let faults = List.choose fileFault blobs
        do! Check.require faults.IsEmpty (MissingEvidence faults)

        return!
            blobs
            |> TaskResult.traverse (fun blob ->
                taskResult {
                    let! bytes = Git.blobContent source.Root blob.Id cancel
                    return { Path = blob.Path; Bytes = bytes }
                })
    }

/// Every file at or below the paths; each path must select something.
let private readAll (source: Source) (paths: string list) (cancel: CancellationToken) : TaskResult<Read list> =
    taskResult {
        let! groups =
            paths |> TaskResult.traverse (fun path -> Git.blobsUnder source.Root source.Commit path cancel)

        let missing =
            List.zip paths groups
            |> List.filter (fun (_, blobs) -> blobs.IsEmpty)
            |> List.map (fun (path, _) -> $"'{path}' is not tracked")

        do! Check.require missing.IsEmpty (MissingEvidence missing)
        return! readBlobs source (List.concat groups) cancel
    }

let private trackedItems
    (source: Source)
    (cancel: CancellationToken)
    (tracked: TrackedFiles)
    : TaskResult<Item list> =
    taskResult {
        let! blobs = Git.blobsUnder source.Root source.Commit tracked.Source cancel
        let selected = blobs |> List.filter _.Path.EndsWith(tracked.Suffix, StringComparison.Ordinal)
        let nothing = MissingEvidence [ $"no tracked file matches '{tracked.Source}'" ]
        do! Check.require (not selected.IsEmpty) nothing
        let! files = readBlobs source selected cancel

        let name (path: string) =
            if tracked.Source.EndsWith '/' then path[tracked.Source.Length ..] else Array.last (path.Split '/')

        return files |> List.map (fun file -> item $"{tracked.Destination}{name file.Path}" file.Bytes)
    }

/// The specs must still be the frozen ones, or the recorded tag would be wrong.
let private requireFrozen
    (source: Source)
    (tag: string)
    (specs: string list)
    (cancel: CancellationToken)
    : TaskResult<unit> =
    taskResult {
        let! drifted =
            specs
            |> TaskResult.traverse (fun spec ->
                taskResult {
                    let! frozen = Git.objectId source.Root $"{source.SpecRef}:{spec}" cancel
                    let! current = Git.objectId source.Root $"{source.Commit}:{spec}" cancel
                    return if frozen = current then None else Some $"'{spec}' differs from {tag}"
                })

        let changes = List.choose id drifted
        do! Check.require changes.IsEmpty (MissingEvidence changes)
    }

let private digests (files: Read list) : FileDigest list =
    files |> List.map (fun file -> Files.digestBytes file.Path file.Bytes)

/// Reads the policy, specs, pins and tracked files of the commit from its git objects.
let committed (source: Source) (policy: Policy) (cancel: CancellationToken) : TaskResult<Committed> =
    taskResult {
        let! specs = readAll source policy.Specs cancel
        do! requireFrozen source policy.SpecTag policy.Specs cancel
        let! tagCommit = Git.objectId source.Root $"{source.SpecRef}^{{commit}}" cancel
        let! pins = readAll source policy.Pins cancel
        let! policyFile = readAll source [ Policy.RelativePath ] cancel
        let! tracked = policy.TrackedFiles |> TaskResult.traverse (trackedItems source cancel)

        let items =
            (policyFile |> List.map (fun file -> item Schema.PolicyEntry file.Bytes))
            @ (specs |> List.map (fun file -> item (Schema.specEntry file.Path) file.Bytes))
            @ (pins |> List.map (fun file -> item (Schema.pinEntry file.Path) file.Bytes))
            @ List.concat tracked

        return
            { Specs =
                { Tag = policy.SpecTag
                  TagCommit = tagCommit
                  Files = digests specs }
              Pins = digests pins
              Items = items }
    }

let private fromFile (entry: string) (digest: FileDigest) (path: string) : Item =
    { Digest = { digest with Path = entry }
      Content = Bundle.FromFile path }

let private serialized (entry: string) (value: 'T) : Item = item entry (Json.serialize value)

/// A required output goes to its LTCB-AUDIT path; anything else stays beside its run.
let private outputEntry (evidence: CommandClass) (output: FileDigest) : string =
    if evidence.RequiredOutputs |> List.exists (Policy.coveredBy output.Path) then
        $"{evidence.BundleRoot}/{output.Path}"
    else
        Schema.classEntry evidence.Name $"{Schema.OutputsDirectory}/{output.Path}"

let private runItems (policy: Policy) (directory: string) (run: RunRecord) : Result<Item list, EvidenceError> =
    Policy.commandClass run.Class policy
    |> Result.map (fun evidence ->
        let classDirectory = Path.Combine(directory, run.Class)

        let log (file: string) (digest: FileDigest) =
            fromFile (Schema.classEntry run.Class file) digest (Path.Combine(classDirectory, file))

        let output (digest: FileDigest) =
            let path = Path.Combine(classDirectory, Schema.OutputsDirectory, digest.Path)
            fromFile (outputEntry evidence digest) digest path

        serialized (Schema.classEntry run.Class Schema.RunFile) run
        :: log Schema.StdoutFile run.Stdout
        :: log Schema.StderrFile run.Stderr
        :: List.map output run.Outputs)

let private attestationItems (directory: string) (statement: Attestation) : Item list =
    let report = statement.Report

    [ serialized (Schema.classEntry statement.Class Schema.AttestationFile) statement
      fromFile
          (Schema.classEntry statement.Class report.Path)
          report
          (Path.Combine(directory, statement.Class, report.Path)) ]

/// Every file of the bundle apart from its manifest, in archive order. `directory` holds the class
/// directories of the commit; it is only read when an item's content is.
let items
    (policy: Policy)
    (committed: Committed)
    (directory: string)
    (runs: RunRecord list)
    (attestations: Attestation list)
    : Result<Item list, EvidenceError> =
    let recorded = runs |> List.map (runItems policy directory)

    match recorded |> List.tryPick (function Error error -> Some error | Ok _ -> None) with
    | Some error -> Error error
    | None ->
        let all =
            committed.Items
            @ (recorded |> List.choose Result.toOption |> List.concat)
            @ List.collect (attestationItems directory) attestations

        let repeated =
            all
            |> List.countBy _.Digest.Path
            |> List.filter (fun (_, count) -> count > 1)
            |> List.map (fun (path, _) -> $"two evidence files claim '{path}'")

        Check.require repeated.IsEmpty (MissingEvidence repeated)
        |> Result.map (fun () ->
            all |> List.sortWith (fun left right -> String.CompareOrdinal(left.Digest.Path, right.Digest.Path)))
