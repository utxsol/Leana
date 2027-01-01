/// Decides whether a bundle is complete, unaltered and successful, from nothing but the bundle and
/// the two tracked files: the manifest and the archive reference.
module Leana.Evidence.Verification

open System
open System.IO
open System.Threading
open System.Threading.Tasks

/// The tracked files of one collected gate.
type GateRecord =
    { Manifest: Manifest
      ManifestBytes: byte[]
      Reference: ArchiveReference }

[<Literal>]
let ManifestFile = "manifest.json"

[<Literal>]
let ReferenceFile = "archive.json"

let readRecord (directory: string) (cancel: CancellationToken) : TaskResult<GateRecord> =
    taskResult {
        let manifestPath = Path.Combine(directory, ManifestFile)
        let! manifest = Json.read<Manifest> manifestPath cancel
        do! Schema.requireVersion manifestPath manifest.SchemaVersion
        let! manifestBytes = TaskResult.ofTask (File.ReadAllBytesAsync(manifestPath, cancel))
        let referencePath = Path.Combine(directory, ReferenceFile)
        let! reference = Json.read<ArchiveReference> referencePath cancel
        do! Schema.requireVersion referencePath reference.SchemaVersion

        return
            { Manifest = manifest
              ManifestBytes = manifestBytes
              Reference = reference }
    }

let private referenceFault (record: GateRecord) : BundleFault option =
    let manifest, reference = record.Manifest, record.Reference

    if reference.ManifestSha256 <> (Files.digestBytes ManifestFile record.ManifestBytes).Sha256 then
        Some(ReferenceMismatch "the archive reference names a different manifest")
    elif
        (reference.Gate, reference.Commit, reference.Revision)
        <> (manifest.Gate, manifest.Commit, manifest.Revision)
    then
        Some(ReferenceMismatch "the archive reference and the manifest name different gates, commits or revisions")
    elif manifest.BundleFormat <> Schema.BundleFormat then
        Some(ReferenceMismatch $"unsupported bundle format '{manifest.BundleFormat}'")
    elif manifest.RunRecordTrust <> Schema.RunRecordTrust then
        Some(ReferenceMismatch "the manifest does not state that run records are unauthenticated")
    elif not (Schema.namesItsCorrection manifest.Revision manifest.Corrects) then
        Some(ReferenceMismatch Schema.CorrectionRule)
    else
        None

/// The class, commit and success of every result in the manifest.
let private results (manifest: Manifest) : (string * string * bool) list =
    (manifest.Runs |> List.map (fun run -> run.Class, run.Commit, run.ExitCode = 0))
    @ (manifest.Attestations |> List.map (fun item -> item.Class, item.Commit, item.Accepted))

let private resultFault (manifest: Manifest) : BundleFault option =
    let results = results manifest
    let present = results |> List.map (fun (name, _, _) -> name)

    let individual (name, commit, succeeded) =
        if commit <> manifest.Commit then Some(ForeignCommit(name, commit))
        elif not succeeded then Some(FailedResult name)
        else None

    let missing = manifest.RequiredClasses |> List.except present |> List.map MissingClass

    let unexpected =
        present
        |> List.countBy id
        |> List.filter (fun (name, count) -> count > 1 || not (List.contains name manifest.RequiredClasses))
        |> List.map (fst >> UnexpectedClass)

    missing @ unexpected @ List.choose individual results |> List.tryHead

/// Entries that the manifest's claims need in the bundle. Outputs may be filed under any directory.
let private requiredEntries (manifest: Manifest) : FileDigest list =
    let filed name file (digest: FileDigest) = { digest with Path = Schema.classEntry name file }

    [ { manifest.Policy with Path = Schema.PolicyEntry }
      for spec in manifest.Specs.Files do
          { spec with Path = Schema.specEntry spec.Path }
      for pin in manifest.Pins do
          { pin with Path = Schema.pinEntry pin.Path }
      for run in manifest.Runs do
          filed run.Class Schema.RunFile (Files.digestBytes "" (Json.serialize run))
          filed run.Class Schema.StdoutFile run.Stdout
          filed run.Class Schema.StderrFile run.Stderr
      for item in manifest.Attestations do
          filed item.Class Schema.AttestationFile (Files.digestBytes "" (Json.serialize item))
          filed item.Class item.Report.Path item.Report ]

let private holdsOutput (files: FileDigest list) (output: FileDigest) : bool =
    files
    |> List.exists (fun file ->
        file.Sha256 = output.Sha256
        && file.Bytes = output.Bytes
        && file.Path.EndsWith("/" + output.Path, StringComparison.Ordinal))

let private evidenceFault (manifest: Manifest) : BundleFault option =
    let unfiled = requiredEntries manifest |> List.except manifest.Files

    let unfiledOutputs =
        manifest.Runs
        |> List.collect _.Outputs
        |> List.filter (fun output -> not (holdsOutput manifest.Files output))

    unfiled @ unfiledOutputs |> List.tryHead |> Option.map (fun file -> MissingEntry file.Path)

let private entryFault (record: GateRecord) (entries: FileDigest list) : BundleFault option =
    let expected =
        Files.digestBytes Schema.ManifestEntry record.ManifestBytes :: record.Manifest.Files

    let expectedByPath = expected |> List.map (fun file -> file.Path, file) |> Map.ofList
    let present = entries |> List.map _.Path |> Set.ofList

    let judge (entry: FileDigest) =
        match expectedByPath.TryFind entry.Path with
        | None -> Some(ExtraEntry entry.Path)
        | Some file when file <> entry -> Some(EntryMismatch entry.Path)
        | Some _ -> None

    let missing =
        expected
        |> List.filter (fun file -> not (present.Contains file.Path))
        |> List.map (fun file -> MissingEntry file.Path)

    List.choose judge entries @ missing |> List.tryHead

let private contentFault
    (limits: Bundle.Limits)
    (record: GateRecord)
    (bundlePath: string)
    (cancel: CancellationToken)
    : Task<BundleFault option> =
    task {
        use stream = File.OpenRead bundlePath

        match! Bundle.inspect limits stream cancel with
        | Error fault -> return Some fault
        | Ok entries -> return entryFault record entries
    }

let private sizeAndDigestFault
    (record: GateRecord)
    (bundlePath: string)
    (cancel: CancellationToken)
    : Task<BundleFault option> =
    task {
        let expected = record.Reference.Bundle
        let bytes = FileInfo(bundlePath).Length

        if bytes <> expected.Bytes then
            return Some(BundleSizeMismatch(expected.Bytes, bytes))
        else
            let! actual = Files.digestAs expected.Path bundlePath cancel

            return
                if actual.Sha256 = expected.Sha256 then
                    None
                else
                    Some(BundleDigestMismatch(expected.Sha256, actual.Sha256))
    }

let private asError (source: string) (fault: BundleFault option) : Result<unit, EvidenceError> =
    match fault with
    | Some fault -> Error(RejectedBundle(source, fault))
    | None -> Ok()

/// Verifies one copy of a bundle; `source` names where the copy came from in an error.
let verify
    (limits: Bundle.Limits)
    (record: GateRecord)
    (source: string)
    (bundlePath: string)
    (cancel: CancellationToken)
    : TaskResult<unit> =
    taskResult {
        do! Check.require (File.Exists bundlePath) (InvalidArgument $"{source}: there is no bundle file to verify")
        do! referenceFault record |> asError source
        do! resultFault record.Manifest |> asError source
        do! evidenceFault record.Manifest |> asError source
        let! altered = TaskResult.ofTask (sizeAndDigestFault record bundlePath cancel)
        do! altered |> asError source
        let! content = TaskResult.ofTask (contentFault limits record bundlePath cancel)
        do! content |> asError source
    }
