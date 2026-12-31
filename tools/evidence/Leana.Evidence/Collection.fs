/// Turns the recorded evidence of one commit into a bundle, its manifest and an archive reference.
module Leana.Evidence.Collection

open System
open System.IO
open System.Threading

/// What to bundle. A revision above 1 must say what it corrects.
type Request =
    { Gate: string
      Commit: string
      Revision: int
      Corrects: Correction option
      Destination: string }

type private Records =
    { Runs: RunRecord list
      Attestations: Attestation list
      Findings: string list }

type Collected = { Directory: string; Record: Verification.GateRecord }

let private describeAltered (evidenceClass: string) (file: string) : string =
    $"{evidenceClass}: '{file}' changed after it was recorded"

let private readRun
    (directory: string)
    (cancel: CancellationToken)
    (evidence: CommandClass)
    : TaskResult<(RunRecord * string list) option> =
    taskResult {
        let path = Path.Combine(directory, evidence.Name, Schema.RunFile)

        if not (File.Exists path) then
            return None
        else
            let! run = Json.read<RunRecord> path cancel
            do! Schema.requireVersion path run.SchemaVersion
            let classDirectory = Path.Combine(directory, evidence.Name)
            let! outputs = Runs.digestOutputs classDirectory cancel

            let! logs =
                [ run.Stdout; run.Stderr ]
                |> TaskResult.traverse (fun log ->
                    TaskResult.ofTask (Files.digestAs log.Path (Path.Combine(classDirectory, log.Path)) cancel))

            let altered =
                List.except (run.Stdout :: run.Stderr :: run.Outputs) (logs @ outputs)
                @ List.except outputs run.Outputs
                |> List.map (fun file -> describeAltered evidence.Name file.Path)
                |> List.distinct

            return Some(run, altered)
    }

let private readAttestation
    (directory: string)
    (cancel: CancellationToken)
    (evidence: AttestedClass)
    : TaskResult<(Attestation * string list) option> =
    taskResult {
        let classDirectory = Path.Combine(directory, evidence.Name)
        let path = Path.Combine(classDirectory, Schema.AttestationFile)

        if not (File.Exists path) then
            return None
        else
            let! item = Json.read<Attestation> path cancel
            do! Schema.requireVersion path item.SchemaVersion
            let report = Path.Combine(classDirectory, item.Report.Path)
            do! Check.require (File.Exists report) (MissingEvidence [ $"{evidence.Name}: no report" ])
            let! digest = TaskResult.ofTask (Files.digestAs item.Report.Path report cancel)

            let altered =
                if digest = item.Report then [] else [ describeAltered evidence.Name item.Report.Path ]

            return Some(item, altered)
    }

let private toolchainFindings (runs: RunRecord list) : string list =
    match runs |> List.map _.Toolchain |> List.distinct with
    | []
    | [ _ ] -> []
    | _ -> [ "the runs used different toolchains" ]

let private readRecords
    (workspace: Runs.Workspace)
    (policy: Policy)
    (gate: GatePolicy)
    (commit: string)
    (cancel: CancellationToken)
    : TaskResult<Records> =
    taskResult {
        let directory = Path.Combine(workspace.Evidence, "runs", commit)
        let isRequired name = List.contains name gate.Classes
        let commands = policy.CommandClasses |> List.filter (fun evidence -> isRequired evidence.Name)
        let attested = policy.AttestedClasses |> List.filter (fun evidence -> isRequired evidence.Name)
        let! runResults = commands |> TaskResult.traverse (readRun directory cancel)
        let! attestationResults = attested |> TaskResult.traverse (readAttestation directory cancel)
        let runs = runResults |> List.choose id |> List.map fst
        let attestations = attestationResults |> List.choose id |> List.map fst

        let altered =
            (runResults |> List.choose id |> List.collect snd)
            @ (attestationResults |> List.choose id |> List.collect snd)

        return
            { Runs = runs
              Attestations = attestations
              Findings = Policy.findings policy gate commit runs attestations @ altered @ toolchainFindings runs }
    }

let private fileEntry (destination: string) (path: string) : Bundle.Entry =
    { Path = destination
      Content = Bundle.FromFile path }

/// A required output goes to its LTCB-AUDIT path; anything else stays beside its run.
let private outputDestination (evidence: CommandClass) (output: FileDigest) : string =
    if evidence.RequiredOutputs |> List.exists (Policy.coveredBy output.Path) then
        $"{evidence.BundleRoot}/{output.Path}"
    else
        Schema.classEntry evidence.Name $"{Schema.OutputsDirectory}/{output.Path}"

let private runEntries (directory: string) (policy: Policy) (run: RunRecord) : Result<Bundle.Entry list, EvidenceError> =
    Policy.commandClass run.Class policy
    |> Result.map (fun evidence ->
        let classDirectory = Path.Combine(directory, run.Class)

        let logs =
            [ Schema.StdoutFile; Schema.StderrFile ]
            |> List.map (fun file -> fileEntry (Schema.classEntry run.Class file) (Path.Combine(classDirectory, file)))

        let outputs =
            run.Outputs
            |> List.map (fun output ->
                fileEntry
                    (outputDestination evidence output)
                    (Path.Combine(classDirectory, Schema.OutputsDirectory, output.Path)))

        { Path = Schema.classEntry run.Class Schema.RunFile
          Content = Bundle.FromBytes(Json.serialize run) }
        :: logs
        @ outputs)

let private attestationEntries (directory: string) (item: Attestation) : Bundle.Entry list =
    [ { Path = Schema.classEntry item.Class Schema.AttestationFile
        Content = Bundle.FromBytes(Json.serialize item) }
      fileEntry
          (Schema.classEntry item.Class item.Report.Path)
          (Path.Combine(directory, item.Class, item.Report.Path)) ]

let private fileEntries
    (root: string)
    (destination: string -> string)
    (files: string list)
    : Result<Bundle.Entry list, EvidenceError> =
    let unsafe = files |> List.filter (Files.isSafeRelativePath >> not)
    let isLinked file = Files.hasLinkedParent root file || Files.isLink (Path.Combine(root, file))
    let linked = files |> List.filter isLinked

    let findings =
        (unsafe |> List.map (fun file -> $"'{file}' is not a safe relative path"))
        @ (linked |> List.map (fun file -> $"'{file}' is or has a symbolic link"))

    Check.require findings.IsEmpty (MissingEvidence findings)
    |> Result.map (fun () ->
        files |> List.map (fun file -> fileEntry (destination file) (Path.Combine(root, file))))

type private Pinned = { Specs: string list; Pins: string list }

let private selectTracked (root: string) (paths: string list) (cancel: CancellationToken) : TaskResult<string list> =
    taskResult {
        let! groups = paths |> TaskResult.traverse (fun path -> Git.trackedUnder root path cancel)

        let missing =
            List.zip paths groups
            |> List.filter (fun (_, files) -> files.IsEmpty)
            |> List.map (fun (path, _) -> $"'{path}' is not tracked")

        do! Check.require missing.IsEmpty (MissingEvidence missing)
        return List.concat groups
    }

let private digestFiles (root: string) (files: string list) (cancel: CancellationToken) : TaskResult<FileDigest list> =
    files
    |> TaskResult.traverse (fun file -> TaskResult.ofTask (Files.digestAs file (Path.Combine(root, file)) cancel))

let private trackedEntries
    (root: string)
    (cancel: CancellationToken)
    (tracked: TrackedFiles)
    : TaskResult<Bundle.Entry list> =
    taskResult {
        let! files = Git.trackedUnder root tracked.Source cancel
        let selected = files |> List.filter _.EndsWith(tracked.Suffix, StringComparison.Ordinal)
        do! Check.require (not selected.IsEmpty) (MissingEvidence [ $"no tracked file matches '{tracked.Source}'" ])

        let name (file: string) =
            if tracked.Source.EndsWith '/' then file[tracked.Source.Length ..] else Array.last (file.Split '/')

        return! fileEntries root (fun file -> $"{tracked.Destination}{name file}") selected
    }

/// The specs must still be the frozen ones, or the recorded tag would be wrong.
let private selectPinned (root: string) (policy: Policy) (cancel: CancellationToken) : TaskResult<Pinned> =
    taskResult {
        let! specs = selectTracked root policy.Specs cancel
        let! pins = selectTracked root policy.Pins cancel
        return { Specs = specs; Pins = pins }
    }

let private specRevision
    (root: string)
    (policy: Policy)
    (specs: string list)
    (cancel: CancellationToken)
    : TaskResult<SpecRevision> =
    taskResult {
        let! tagCommit = Git.objectId root $"{policy.SpecTag}^{{commit}}" cancel

        let! drifted =
            policy.Specs
            |> TaskResult.traverse (fun spec ->
                taskResult {
                    let! frozen = Git.objectId root $"{policy.SpecTag}:{spec}" cancel
                    let! current = Git.objectId root $"HEAD:{spec}" cancel
                    return if frozen = current then None else Some $"'{spec}' differs from {policy.SpecTag}"
                })

        let changes = List.choose id drifted
        do! Check.require changes.IsEmpty (MissingEvidence changes)
        let! files = digestFiles root specs cancel

        return
            { Tag = policy.SpecTag
              TagCommit = tagCommit
              Files = files }
    }

let private requireDistinctPaths (entries: Bundle.Entry list) : Result<unit, EvidenceError> =
    let repeated =
        entries
        |> List.countBy _.Path
        |> List.filter (fun (_, count) -> count > 1)
        |> List.map (fun (path, _) -> $"two evidence files claim '{path}'")

    Check.require repeated.IsEmpty (MissingEvidence repeated)

let private gatherEntries
    (workspace: Runs.Workspace)
    (policy: Policy)
    (commit: string)
    (records: Records)
    (pinned: Pinned)
    (cancel: CancellationToken)
    : TaskResult<Bundle.Entry list> =
    taskResult {
        let directory = Path.Combine(workspace.Evidence, "runs", commit)

        let! runs =
            records.Runs
            |> TaskResult.traverse (fun run -> taskResult { return! runEntries directory policy run })

        let! tracked = policy.TrackedFiles |> TaskResult.traverse (trackedEntries workspace.Root cancel)
        let! policyEntry = fileEntries workspace.Root (fun _ -> Schema.PolicyEntry) [ Policy.RelativePath ]
        let! specEntries = fileEntries workspace.Root Schema.specEntry pinned.Specs
        let! pinEntries = fileEntries workspace.Root Schema.pinEntry pinned.Pins

        let entries =
            policyEntry
            @ specEntries
            @ pinEntries
            @ List.concat runs
            @ List.collect (attestationEntries directory) records.Attestations
            @ List.concat tracked

        do! requireDistinctPaths entries
        return entries
    }

let private requireRevision (request: Request) : Result<unit, EvidenceError> =
    let isValid =
        match request.Corrects with
        | None -> request.Revision = Schema.FirstRevision
        | Some correction ->
            correction.Revision >= Schema.FirstRevision
            && request.Revision > correction.Revision
            && not (String.IsNullOrWhiteSpace correction.Reason)

    Check.require
        isValid
        (InvalidArgument "revision 1 corrects nothing; a higher one must name an earlier revision and a reason")

let private buildManifest
    (workspace: Runs.Workspace)
    (policy: Policy)
    (gate: GatePolicy)
    (request: Request)
    (records: Records)
    (entries: Bundle.Entry list)
    (pinned: Pinned)
    (cancel: CancellationToken)
    : TaskResult<Manifest> =
    taskResult {
        let! specs = specRevision workspace.Root policy pinned.Specs cancel
        let! pins = digestFiles workspace.Root pinned.Pins cancel

        let! policyDigest =
            TaskResult.ofTask (
                Files.digestAs Policy.RelativePath (Path.Combine(workspace.Root, Policy.RelativePath)) cancel
            )

        let! files =
            entries
            |> List.sortWith (fun left right -> String.CompareOrdinal(left.Path, right.Path))
            |> TaskResult.traverse (Bundle.digestEntry cancel >> TaskResult.ofTask)

        return
            { SchemaVersion = Schema.Version
              Gate = gate.Name
              Commit = request.Commit
              Revision = request.Revision
              Corrects = request.Corrects
              BundleFormat = Schema.BundleFormat
              Policy = policyDigest
              Specs = specs
              Pins = pins
              Toolchain = records.Runs |> List.tryHead |> Option.map _.Toolchain |> Option.defaultValue []
              RequiredClasses = gate.Classes
              Runs = records.Runs
              Attestations = records.Attestations
              Files = files }
    }

let private writeCollected
    (directory: string)
    (manifest: Manifest)
    (entries: Bundle.Entry list)
    (cancel: CancellationToken)
    : TaskResult<Verification.GateRecord> =
    taskResult {
        let manifestBytes = Json.serialize manifest
        let name = $"{Schema.identity manifest.Gate manifest.Commit manifest.Revision}.tar.gz"
        let bundlePath = Path.Combine(directory, name)

        let manifestEntry: Bundle.Entry =
            { Path = Schema.ManifestEntry
              Content = Bundle.FromBytes manifestBytes }

        do!
            TaskResult.ofTask (
                task {
                    use destination = File.Create bundlePath
                    do! Bundle.write destination (manifestEntry :: entries) cancel
                }
            )

        let! bundle = TaskResult.ofTask (Files.digestAs name bundlePath cancel)

        let reference =
            { SchemaVersion = Schema.Version
              Gate = manifest.Gate
              Commit = manifest.Commit
              Revision = manifest.Revision
              ManifestSha256 = (Files.digestBytes Verification.ManifestFile manifestBytes).Sha256
              Bundle = bundle
              Copies = [] }

        do! Files.writeNew (Path.Combine(directory, Verification.ManifestFile)) manifestBytes cancel
        do! Files.writeNew (Path.Combine(directory, Verification.ReferenceFile)) (Json.serialize reference) cancel

        let record: Verification.GateRecord =
            { Manifest = manifest
              ManifestBytes = manifestBytes
              Reference = reference }

        return record
    }

/// Checks a freshly written bundle the way an upload and an approval will.
let private checkCollected
    (identity: Scan.Identity)
    (policy: Policy)
    (directory: string)
    (record: Verification.GateRecord)
    (cancel: CancellationToken)
    : TaskResult<unit> =
    taskResult {
        let bundlePath = Path.Combine(directory, record.Reference.Bundle.Path)
        do! Verification.verify Bundle.standardLimits record "the new bundle" bundlePath cancel
        do! Scan.bundle identity policy.ScanAllowances Bundle.standardLimits bundlePath cancel
    }

/// Bundles the evidence of a gate at the checked-out commit into a new directory. A bundle that
/// fails verification or the scan for sensitive data is removed again; the recorded runs stay.
let collect
    (workspace: Runs.Workspace)
    (policy: Policy)
    (identity: Scan.Identity)
    (request: Request)
    (cancel: CancellationToken)
    : TaskResult<Collected> =
    taskResult {
        let destination, commit = request.Destination, request.Commit
        let! gate = Policy.gate request.Gate policy
        do! requireRevision request
        do! Git.requireAt workspace.Root commit cancel
        do! Check.require (not (Directory.Exists destination)) (AlreadyExists destination)
        let! records = readRecords workspace policy gate commit cancel
        do! Check.require records.Findings.IsEmpty (MissingEvidence records.Findings)
        let! pinned = selectPinned workspace.Root policy cancel
        let! entries = gatherEntries workspace policy commit records pinned cancel
        let! manifest = buildManifest workspace policy gate request records entries pinned cancel
        Directory.CreateDirectory destination |> ignore
        let! record = writeCollected destination manifest entries cancel

        do!
            task {
                let! result = checkCollected identity policy destination record cancel

                if Result.isError result then
                    Directory.Delete(destination, true)

                return result
            }

        return { Directory = destination; Record = record }
    }
