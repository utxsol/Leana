/// The way of a bundle from candidate to accepted gate:
/// upload, validate each copy, record the user's approval, publish each copy, accept.
module Leana.Evidence.Approval

open System
open System.IO
open System.Threading
open Leana.Evidence.Stores
open Leana.Evidence.Verification

/// Everything an operation on a collected or accepted record needs. The stores and requirements
/// are not among them: they come from the trusted branch.
type Session =
    { Root: string
      Directory: string
      Identity: Scan.Identity }

type private Subject =
    { Record: GateRecord
      Key: BundleKey
      Trust: Trust.Requirements
      Gate: GatePolicy }

let private difference (expected: FileDigest list) (actual: FileDigest list) : string list =
    let paths (files: FileDigest list) = files |> List.map _.Path |> Set.ofList

    let describe (file: FileDigest) =
        if not ((paths actual).Contains file.Path) then
            $"the manifest lacks '{file.Path}'"
        else
            $"the manifest misstates '{file.Path}'"

    let extra =
        Set.difference (paths actual) (paths expected)
        |> Seq.map (fun path -> $"the manifest adds '{path}'")
        |> List.ofSeq

    let wrong = List.except actual expected |> List.map describe

    match wrong @ extra with
    | [] when actual <> expected -> [ "the manifest lists its files in another order or twice" ]
    | findings -> findings

/// Everything the manifest states about the commit, derived again from git and the run records.
let private derivedFindings
    (session: Session)
    (trust: Trust.Requirements)
    (manifest: Manifest)
    (cancel: CancellationToken)
    : TaskResult<string list> =
    taskResult {
        let! specRef = Trust.fetchSpecTag session.Root trust.Policy.SpecTag cancel

        let source: Contents.Source =
            { Root = session.Root
              Commit = manifest.Commit
              SpecRef = specRef }

        let! committed = Contents.committed source trust.Policy cancel
        // No content is read here, so no run directory is needed.
        let! items = Contents.items trust.Policy committed "" manifest.Runs manifest.Attestations
        let! policyBytes = Git.fileAt session.Root manifest.Commit Policy.RelativePath cancel

        return
            [ if manifest.Policy <> Files.digestBytes Policy.RelativePath policyBytes then
                  "the manifest names another policy than its commit holds"
              if manifest.Specs <> committed.Specs then
                  "the manifest misstates the frozen specs or their tag"
              if manifest.Pins <> committed.Pins then
                  "the manifest misstates the pinned toolchain inputs"
              if manifest.Runs |> List.exists (fun run -> run.Toolchain <> manifest.Toolchain) then
                  "the manifest names another toolchain than its runs"
              yield! difference (items |> List.map _.Digest) manifest.Files ]
    }

/// A correction must name an earlier revision that a required store still holds, byte for byte.
let private correctionFindings
    (trust: Trust.Requirements)
    (manifest: Manifest)
    (cancel: CancellationToken)
    : TaskResult<string list> =
    taskResult {
        match manifest.Corrects with
        | _ when not (Schema.namesItsCorrection manifest.Revision manifest.Corrects) -> return [ Schema.CorrectionRule ]
        | None -> return []
        | Some correction ->
            let identity = Schema.identity manifest.Gate manifest.Commit correction.Revision
            let key = { Identity = identity; File = $"{identity}.tar.gz" }
            let! held = trust.Stores |> TaskResult.traverse (holds key correction.BundleSha256 cancel)

            let missing =
                $"no required store holds revision {correction.Revision} with sha256 {correction.BundleSha256}, "
                + "which this revision says it corrects"

            return if List.contains true held then [] else [ missing ]
    }

let private gateFindings
    (session: Session)
    (trust: Trust.Requirements)
    (gate: GatePolicy)
    (manifest: Manifest)
    (cancel: CancellationToken)
    : TaskResult<unit> =
    taskResult {
        let! committedAt = Git.commitTime session.Root manifest.Commit cancel
        let! derived = derivedFindings session trust manifest cancel
        let! correction = correctionFindings trust manifest cancel
        let policy = trust.Policy

        let findings =
            [ if manifest.RequiredClasses <> gate.Classes then
                  "the manifest requires different classes than the trusted policy"
              yield! Policy.findings policy gate manifest.Commit committedAt manifest.Runs manifest.Attestations
              yield! derived
              yield! correction ]

        do! Check.require findings.IsEmpty (MissingEvidence findings)
    }

/// An accepted record keeps the requirements it was accepted under; anything else meets today's.
let private openSubject (session: Session) (accepted: bool) (cancel: CancellationToken) : TaskResult<Subject> =
    taskResult {
        let! record = readRecord session.Directory cancel
        let! key = keyOf record.Reference
        let manifest = record.Manifest
        let! newest = Trust.tip session.Root cancel

        let requirementsAt =
            match record.Reference.TrustedCommit with
            | Some commit when accepted -> commit
            | Some _
            | None -> newest

        let! trust = Trust.at session.Root requirementsAt cancel
        do! Trust.requireOnTrusted session.Root manifest.Commit trust.Commit "the evidence's commit" cancel
        let! gate = Policy.gate manifest.Gate trust.Policy
        do! gateFindings session trust gate manifest cancel

        return
            { Record = record
              Key = key
              Trust = trust
              Gate = gate }
    }

/// The tool that records a decision must itself be built from a clean, trusted commit.
let private trustedCheckout (session: Session) (subject: Subject) (cancel: CancellationToken) : TaskResult<string> =
    taskResult {
        do! Git.requireClean session.Root cancel
        let! commit = Git.head session.Root cancel
        do! Trust.requireOnTrusted session.Root commit subject.Trust.Commit "the checked out commit" cancel
        return commit
    }

let private requireStorable (subject: Subject) : Result<unit, EvidenceError> =
    Check.require
        (subject.Gate.Approvable || subject.Trust.AcceptsRehearsals)
        (InvalidArgument $"these stores take no rehearsals such as '{subject.Gate.Name}'")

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
        let allowances = subject.Trust.Policy.ScanAllowances
        do! Scan.bundle session.Identity allowances Bundle.standardLimits source path cancel
    }

/// Scans a document that will be committed to the public repository.
let private scanPublic
    (session: Session)
    (subject: Subject)
    (file: string)
    (bytes: byte[])
    (cancel: CancellationToken)
    : TaskResult<unit> =
    Scan.document session.Identity subject.Trust.Policy.ScanAllowances file bytes cancel

let private writePublic
    (session: Session)
    (subject: Subject)
    (file: string)
    (bytes: byte[])
    (cancel: CancellationToken)
    : TaskResult<unit> =
    taskResult {
        do! scanPublic session subject file bytes cancel
        do! Files.writeNew (Path.Combine(session.Directory, file)) bytes cancel
    }

/// Verifies and scans a collected bundle, then uploads it to one store as a candidate.
let upload (session: Session) (storeName: string) (cancel: CancellationToken) : TaskResult<IEvidenceStore> =
    taskResult {
        let! subject = openSubject session false cancel
        let! store = select subject.Trust.Stores storeName
        do! requireStorable subject
        let path = Path.Combine(session.Directory, subject.Key.File)
        do! checkCopy session subject "the collected directory" path cancel
        do! scanPublic session subject ReferenceFile (Json.serialize subject.Record.Reference) cancel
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
        let! subject = openSubject session false cancel
        let! store = select subject.Trust.Stores storeName
        let! commit = trustedCheckout session subject cancel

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
        do! writePublic session subject file (Json.serialize validation) cancel
        return validation
    }

let private readDossier (session: Session) (subject: Subject) (cancel: CancellationToken) =
    taskResult {
        let names = subject.Trust.Policy.RequiredStores
        let! dossier = Dossier.read session.Directory names cancel

        for validation in dossier.Validations do
            do!
                Trust.requireOnTrusted
                    session.Root
                    validation.ToolCommit
                    subject.Trust.Commit
                    "the validating tool's commit"
                    cancel

        return dossier
    }

/// Records where the project owner approved this very bundle.
let recordApproval
    (session: Session)
    (approvedBy: string)
    (reference: string)
    (cancel: CancellationToken)
    : TaskResult<unit> =
    taskResult {
        let! subject = openSubject session false cancel
        let! _ = trustedCheckout session subject cancel
        let! dossier = readDossier session subject cancel
        do! Dossier.requireValidations subject.Record.Reference subject.Trust.Stores dossier
        let approval = Json.serialize (Dossier.createApproval subject.Record approvedBy reference)
        do! writePublic session subject Dossier.ApprovalFile approval cancel
    }

let private requireDossier (session: Session) (subject: Subject) (cancel: CancellationToken) : TaskResult<unit> =
    taskResult {
        let! dossier = readDossier session subject cancel
        do! Dossier.require subject.Record.Reference subject.Trust.Stores dossier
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
        let! subject = openSubject session false cancel
        let! store = select subject.Trust.Stores storeName
        let! _ = trustedCheckout session subject cancel
        do! requireStorable subject
        do! requireDossier session subject cancel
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
        do! requireDossier session subject cancel
        return! subject.Trust.Stores |> TaskResult.traverse (requireAcceptedCopy session subject cancel)
    }

/// Repeats every check of an approval for a collected or tracked record.
let audit (session: Session) (cancel: CancellationToken) : TaskResult<StoredCopy list> =
    taskResult {
        let! subject = openSubject session true cancel
        return! requireAccepted session subject cancel
    }

let private acceptanceDirectory (root: string) (reference: ArchiveReference) : string =
    Path.Combine(root, "audit", "gates", reference.Gate, reference.Commit, $"r{reference.Revision}")

/// The manifest, the reference naming the accepted copies, and the dossier.
let private acceptanceFiles
    (session: Session)
    (subject: Subject)
    (copies: StoredCopy list)
    (cancel: CancellationToken)
    : TaskResult<(string * byte[]) list> =
    taskResult {
        let accepted =
            { subject.Record.Reference with
                Copies = copies
                TrustedCommit = Some subject.Trust.Commit }

        let dossierFiles =
            Dossier.ApprovalFile :: List.map Dossier.validationFile subject.Trust.Policy.RequiredStores

        let! dossier =
            dossierFiles
            |> TaskResult.traverse (fun file ->
                taskResult {
                    let path = Path.Combine(session.Directory, file)
                    let! bytes = TaskResult.ofTask (File.ReadAllBytesAsync(path, cancel))
                    return file, bytes
                })

        return
            (ManifestFile, subject.Record.ManifestBytes)
            :: (ReferenceFile, Json.serialize accepted)
            :: dossier
    }

/// The approving environment must still give the tools the evidence was recorded with.
let private requireSameTools (session: Session) (subject: Subject) (cancel: CancellationToken) : TaskResult<unit> =
    taskResult {
        let! present = Runs.toolchain session.Root subject.Trust.Policy.Tools cancel
        let findings = [ "the runs used other tools than this environment has; enter the commit's dev shell" ]
        do! Check.require (subject.Record.Manifest.Toolchain = present) (MissingEvidence findings)
    }

/// Writes the acceptance record into `audit/gates/`, only once every check has passed.
let approve (session: Session) (cancel: CancellationToken) : TaskResult<string> =
    taskResult {
        let! subject = openSubject session false cancel
        do! Check.require subject.Gate.Approvable (GateNotApprovable subject.Gate.Name)
        // Before the checkout is judged: an earlier acceptance left there also makes it dirty.
        let destination = acceptanceDirectory session.Root subject.Record.Reference
        do! Check.require (not (Directory.Exists destination)) (AlreadyExists destination)
        let! _ = trustedCheckout session subject cancel
        do! requireSameTools session subject cancel
        let! copies = requireAccepted session subject cancel
        let! files = acceptanceFiles session subject copies cancel

        for file, bytes in files do
            do! scanPublic session subject file bytes cancel

        return! Files.writeDirectory destination files cancel
    }
