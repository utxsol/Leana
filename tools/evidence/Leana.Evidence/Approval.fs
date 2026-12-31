/// The way of a bundle from candidate to accepted gate:
/// upload, validate each copy, record the user's approval, publish each copy, accept.
module Leana.Evidence.Approval

open System
open System.IO
open System.Threading
open Leana.Evidence.Stores
open Leana.Evidence.Verification

/// Everything an operation on a collected or accepted record needs.
type Session =
    { Root: string
      Directory: string
      Identity: Scan.Identity
      Configuration: Configuration }

type private Subject =
    { Record: GateRecord
      Key: BundleKey
      Policy: Policy
      Gate: GatePolicy }

/// The policy is read from the evidence's own commit, so a manifest cannot choose its requirements.
let private openSubject (session: Session) (cancel: CancellationToken) : TaskResult<Subject> =
    taskResult {
        let! record = readRecord session.Directory cancel
        let! key = keyOf record.Reference
        let manifest = record.Manifest
        do! Git.requireCommitId manifest.Commit
        let! bytes = Git.fileAt session.Root manifest.Commit Policy.RelativePath cancel
        let! policy = Policy.parse bytes
        let! gate = Policy.gate manifest.Gate policy

        let findings =
            [ if manifest.Policy <> Files.digestBytes Policy.RelativePath bytes then
                  "the manifest was collected under a different policy"
              if manifest.RequiredClasses <> gate.Classes then
                  "the manifest requires different classes than the policy"
              if manifest.Specs.Tag <> policy.SpecTag then
                  "the manifest names a different spec tag than the policy"
              if Set(manifest.Specs.Files |> List.map _.Path) <> Set(policy.Specs) then
                  "the manifest lists different specs than the policy"
              yield! Policy.findings policy gate manifest.Commit manifest.Runs manifest.Attestations ]

        do! Check.require findings.IsEmpty (MissingEvidence findings)

        return
            { Record = record
              Key = key
              Policy = policy
              Gate = gate }
    }

let private requireStorable (session: Session) (subject: Subject) : Result<unit, EvidenceError> =
    Check.require
        (subject.Gate.Approvable || session.Configuration.AcceptsRehearsals)
        (InvalidArgument $"these stores take no rehearsals such as '{subject.Gate.Name}'")

let private requiredStores (session: Session) (subject: Subject) : Result<IEvidenceStore list, EvidenceError> =
    let found = subject.Policy.RequiredStores |> List.map (select session.Configuration.Stores)

    match found |> List.tryPick (function Error error -> Some error | Ok _ -> None) with
    | Some error -> Error error
    | None -> Ok(found |> List.choose Result.toOption)

/// Verifies one copy and scans it, as every party must before relying on it.
let private checkCopy
    (session: Session)
    (subject: Subject)
    (source: string)
    (path: string)
    (cancel: CancellationToken)
    : TaskResult<unit> =
    taskResult {
        do! verify Bundle.standardLimits subject.Record source path cancel
        do! Scan.bundle session.Identity subject.Policy.ScanAllowances Bundle.standardLimits path cancel
    }

/// Scans a document that will be committed to the public repository, then writes it.
let private writePublic
    (session: Session)
    (subject: Subject)
    (directory: string)
    (file: string)
    (bytes: byte[])
    (cancel: CancellationToken)
    : TaskResult<unit> =
    taskResult {
        do! Scan.document session.Identity subject.Policy.ScanAllowances file bytes cancel
        do! Files.writeNew (Path.Combine(directory, file)) bytes cancel
    }

/// Verifies and scans a collected bundle, then uploads it to one store as a candidate.
let upload (session: Session) (storeName: string) (cancel: CancellationToken) : TaskResult<IEvidenceStore> =
    taskResult {
        let! store = select session.Configuration.Stores storeName
        let! subject = openSubject session cancel
        do! requireStorable session subject
        let path = Path.Combine(session.Directory, subject.Key.File)
        do! checkCopy session subject "the collected directory" path cancel
        let reference = Json.serialize subject.Record.Reference
        do! Scan.document session.Identity subject.Policy.ScanAllowances ReferenceFile reference cancel
        do! store.Upload(subject.Key, path, cancel)
        return store
    }

/// Fetches one store's copy and hands it to the caller only after it has been verified.
let fetch (record: GateRecord) (store: IEvidenceStore) (destination: string) (cancel: CancellationToken) : TaskResult<unit> =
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

let private toolCommit (session: Session) (cancel: CancellationToken) : TaskResult<string> =
    taskResult {
        do! Git.requireClean session.Root cancel
        return! Git.head session.Root cancel
    }

let private validationOf
    (subject: Subject)
    (store: IEvidenceStore)
    (reviewer: string)
    (toolCommit: string)
    (digest: FileDigest)
    (outcome: Result<unit, EvidenceError>)
    : StoreValidation =
    { SchemaVersion = Schema.Version
      Reviewer = reviewer
      Store = store.Name
      Location = store.Location
      Gate = subject.Record.Reference.Gate
      Commit = subject.Record.Reference.Commit
      Revision = subject.Record.Reference.Revision
      BundleSha256 = digest.Sha256
      ManifestSha256 = (Files.digestBytes ManifestFile subject.Record.ManifestBytes).Sha256
      ToolCommit = toolCommit
      ValidatedAt = DateTimeOffset.UtcNow
      Passed = Result.isOk outcome
      Detail =
        match outcome with
        | Ok() -> ""
        | Error error -> EvidenceError.describe error }

/// For the independent reviewer: fetches one store's copy afresh, checks everything and records the
/// result beside the manifest. A bad copy is recorded as a failure; an unreachable store is an error.
let validate
    (session: Session)
    (storeName: string)
    (reviewer: string)
    (cancel: CancellationToken)
    : TaskResult<StoreValidation> =
    taskResult {
        let! store = select session.Configuration.Stores storeName
        let! subject = openSubject session cancel
        let! commit = toolCommit session cancel

        let! validation =
            Files.withTemporaryDirectory (fun directory ->
                taskResult {
                    let path = Path.Combine(directory, subject.Key.File)
                    do! store.Fetch(subject.Key, path, cancel)
                    let! digest = TaskResult.ofTask (Files.digestAs subject.Key.File path cancel)
                    let! outcome = TaskResult.ofTask (checkCopy session subject $"store '{store.Name}'" path cancel)
                    return validationOf subject store reviewer commit digest outcome
                })

        let file = Dossier.validationFile store.Name
        do! writePublic session subject session.Directory file (Json.serialize validation) cancel
        return validation
    }

/// Records where the project owner approved this very bundle.
let recordApproval
    (session: Session)
    (approvedBy: string)
    (reference: string)
    (cancel: CancellationToken)
    : TaskResult<unit> =
    taskResult {
        let! subject = openSubject session cancel
        let! stores = requiredStores session subject
        let! dossier = Dossier.read session.Directory subject.Policy.RequiredStores cancel
        do! Dossier.requireValidations subject.Record.Reference stores dossier
        let approval = Json.serialize (Dossier.createApproval subject.Record approvedBy reference)
        do! writePublic session subject session.Directory Dossier.ApprovalFile approval cancel
    }

let private requireDossier
    (session: Session)
    (subject: Subject)
    (cancel: CancellationToken)
    : TaskResult<IEvidenceStore list> =
    taskResult {
        let! stores = requiredStores session subject
        let! dossier = Dossier.read session.Directory subject.Policy.RequiredStores cancel
        do! Dossier.require subject.Record.Reference stores dossier
        return stores
    }

let private fetchAndCheck
    (session: Session)
    (subject: Subject)
    (cancel: CancellationToken)
    (store: IEvidenceStore)
    : TaskResult<unit> =
    Files.withTemporaryDirectory (fun directory ->
        taskResult {
            let path = Path.Combine(directory, subject.Key.File)
            do! store.Fetch(subject.Key, path, cancel)
            do! checkCopy session subject $"store '{store.Name}'" path cancel
        })

/// Makes one store's candidate accepted and immutable. This needs the complete dossier, and cannot
/// be undone.
let publish (session: Session) (storeName: string) (cancel: CancellationToken) : TaskResult<IEvidenceStore> =
    taskResult {
        let! store = select session.Configuration.Stores storeName
        let! subject = openSubject session cancel
        do! requireStorable session subject
        let! _ = requireDossier session subject cancel
        do! fetchAndCheck session subject cancel store
        do! store.Publish(subject.Key, cancel)
        do! fetchAndCheck session subject cancel store
        return store
    }

let private requireAcceptedCopy
    (session: Session)
    (subject: Subject)
    (cancel: CancellationToken)
    (store: IEvidenceStore)
    : TaskResult<StoredCopy> =
    taskResult {
        let! state = store.State(subject.Key, cancel)

        do!
            Check.require
                (state = Accepted)
                (WrongBundleState(store.Name, $"{subject.Key.Identity} is {state}, not accepted and immutable"))

        do! fetchAndCheck session subject cancel store
        return { Store = store.Name; Location = store.Location }
    }

/// Requires a complete dossier and an accepted, immutable, intact copy in every required store.
let private requireAccepted (session: Session) (subject: Subject) (cancel: CancellationToken) =
    taskResult {
        let! stores = requireDossier session subject cancel
        return! stores |> TaskResult.traverse (requireAcceptedCopy session subject cancel)
    }

/// Repeats every check of an approval for a collected or tracked record.
let audit (session: Session) (cancel: CancellationToken) : TaskResult<StoredCopy list> =
    taskResult {
        let! subject = openSubject session cancel
        return! requireAccepted session subject cancel
    }

let private acceptanceDirectory (root: string) (reference: ArchiveReference) : string =
    Path.Combine(root, "audit", "gates", reference.Gate, reference.Commit, $"r{reference.Revision}")

/// Writes the acceptance record into `audit/gates/`, only once every check has passed.
let approve (session: Session) (cancel: CancellationToken) : TaskResult<string> =
    taskResult {
        let! subject = openSubject session cancel
        do! Check.require subject.Gate.Approvable (GateNotApprovable subject.Gate.Name)
        let destination = acceptanceDirectory session.Root subject.Record.Reference
        do! Check.require (not (Directory.Exists destination)) (AlreadyExists destination)
        let! copies = requireAccepted session subject cancel
        let reference = Json.serialize { subject.Record.Reference with Copies = copies }
        let dossierFiles = Dossier.ApprovalFile :: List.map Dossier.validationFile subject.Policy.RequiredStores

        let! dossier =
            dossierFiles
            |> TaskResult.traverse (fun file ->
                taskResult {
                    let path = Path.Combine(session.Directory, file)
                    let! bytes = TaskResult.ofTask (File.ReadAllBytesAsync(path, cancel))
                    return file, bytes
                })

        let files = (ManifestFile, subject.Record.ManifestBytes) :: (ReferenceFile, reference) :: dossier

        for file, bytes in files do
            do! Scan.document session.Identity subject.Policy.ScanAllowances file bytes cancel

        Directory.CreateDirectory destination |> ignore

        for file, bytes in files do
            do! Files.writeNew (Path.Combine(destination, file)) bytes cancel

        return destination
    }
