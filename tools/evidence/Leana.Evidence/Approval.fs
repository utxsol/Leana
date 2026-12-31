/// Publishes, recovers and re-checks bundles, and writes the tracked record of an accepted gate.
module Leana.Evidence.Approval

open System.IO
open System.Threading
open Leana.Evidence.Stores
open Leana.Evidence.Verification

/// A primary copy and a backup.
[<Literal>]
let private MinimumStores = 2

/// Verifies a collected bundle and sends it to one store.
let publish
    (directory: string)
    (cancel: CancellationToken)
    (store: IEvidenceStore)
    : TaskResult<unit> =
    taskResult {
        let! record = readRecord directory cancel
        let! key = keyOf record.Reference
        let bundlePath = Path.Combine(directory, key.File)
        do! verify Bundle.standardLimits record "the collected directory" bundlePath cancel
        do! store.Publish(key, bundlePath, cancel)
    }

/// Fetches one store's copy and verifies it before the caller sees it.
let fetch
    (record: GateRecord)
    (destination: string)
    (cancel: CancellationToken)
    (store: IEvidenceStore)
    : TaskResult<unit> =
    taskResult {
        do! Check.require (not (File.Exists destination)) (AlreadyExists destination)
        let! key = keyOf record.Reference

        return!
            Files.withTemporaryDirectory (fun directory ->
                taskResult {
                    let candidate = Path.Combine(directory, key.File)
                    do! store.Fetch(key, candidate, cancel)
                    do! verify Bundle.standardLimits record $"store '{store.Name}'" candidate cancel
                    File.Move(candidate, destination)
                })
    }

/// Fetches and verifies the copy in every configured store, of which there must be at least two.
let verifyCopies
    (record: GateRecord)
    (stores: IEvidenceStore list)
    (cancel: CancellationToken)
    : TaskResult<StoredCopy list> =
    taskResult {
        do!
            Check.require
                (stores.Length >= MinimumStores)
                (InvalidArgument $"{MinimumStores} independent stores are required, {stores.Length} configured")

        return!
            Files.withTemporaryDirectory (fun directory ->
                stores
                |> TaskResult.traverse (fun store ->
                    taskResult {
                        do! fetch record (Path.Combine(directory, store.Name)) cancel store
                        return { Store = store.Name; Location = store.Location }
                    }))
    }

/// The policy is read from the approved commit, so the manifest cannot choose its own requirements.
let private requirePolicy (root: string) (record: GateRecord) (cancel: CancellationToken) : TaskResult<unit> =
    taskResult {
        let manifest = record.Manifest
        do! Git.requireCommitId manifest.Commit
        let! bytes = Git.fileAt root manifest.Commit Policy.RelativePath cancel
        let! policy = Policy.parse bytes
        let! gate = Policy.gate manifest.Gate policy
        do! Check.require gate.Approvable (GateNotApprovable gate.Name)

        let findings =
            [ if manifest.Policy <> Files.digestBytes Policy.RelativePath bytes then
                  "the manifest was collected under a different policy"
              if manifest.RequiredClasses <> gate.Classes then
                  "the manifest requires different classes than the policy"
              yield! Policy.findings policy gate manifest.Commit manifest.Runs manifest.Attestations ]

        do! Check.require findings.IsEmpty (MissingEvidence findings)
    }

/// Writes `audit/gates/<gate>/<commit>/`, only once every store has given back a good copy.
let approve
    (root: string)
    (collected: string)
    (gate: string)
    (commit: string)
    (stores: IEvidenceStore list)
    (cancel: CancellationToken)
    : TaskResult<string> =
    taskResult {
        let! record = readRecord collected cancel
        let isRequested = record.Manifest.Gate = gate && record.Manifest.Commit = commit
        do! Check.require isRequested (InvalidArgument $"{collected} does not hold gate '{gate}' at {commit}")
        do! requirePolicy root record cancel
        let destination = Path.Combine(root, "audit", "gates", gate, commit)
        do! Check.require (not (Directory.Exists destination)) (AlreadyExists destination)
        let! copies = verifyCopies record stores cancel
        let reference = { record.Reference with Copies = copies }
        Directory.CreateDirectory destination |> ignore
        do! Files.writeNew (Path.Combine(destination, ManifestFile)) record.ManifestBytes cancel
        do! Files.writeNew (Path.Combine(destination, ReferenceFile)) (Json.serialize reference) cancel
        return destination
    }
