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
      Toolchain: ToolRecord list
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

/// A record must name the very tools this environment has, not merely some with the right names.
let private toolchainFindings (present: ToolRecord list) (runs: RunRecord list) : string list =
    runs
    |> List.filter (fun run -> run.Toolchain <> present)
    |> List.map (fun run -> $"{run.Class}: recorded with other tools than this environment has")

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
        let! committedAt = Git.commitTime workspace.Root commit cancel
        let! present = Runs.toolchain workspace.Root policy.Tools cancel

        let altered =
            (runResults |> List.choose id |> List.collect snd)
            @ (attestationResults |> List.choose id |> List.collect snd)

        return
            { Runs = runs
              Attestations = attestations
              Toolchain = present
              Findings =
                Policy.findings policy gate commit committedAt runs attestations
                @ altered
                @ toolchainFindings present runs }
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
    (gate: GatePolicy)
    (request: Request)
    (records: Records)
    (committed: Contents.Committed)
    (items: Contents.Item list)
    (cancel: CancellationToken)
    : TaskResult<Manifest> =
    taskResult {
        let! policyBytes = Git.fileAt workspace.Root request.Commit Policy.RelativePath cancel

        return
            { SchemaVersion = Schema.Version
              Gate = gate.Name
              Commit = request.Commit
              Revision = request.Revision
              Corrects = request.Corrects
              RunRecordTrust = Schema.RunRecordTrust
              BundleFormat = Schema.BundleFormat
              Policy = Files.digestBytes Policy.RelativePath policyBytes
              Specs = committed.Specs
              Pins = committed.Pins
              Toolchain = records.Toolchain
              RequiredClasses = gate.Classes
              Runs = records.Runs
              Attestations = records.Attestations
              Files = items |> List.map _.Digest }
    }

let private writeCollected
    (directory: string)
    (manifest: Manifest)
    (items: Contents.Item list)
    (cancel: CancellationToken)
    : TaskResult<Verification.GateRecord> =
    taskResult {
        let manifestBytes = Json.serialize manifest
        let name = $"{Schema.identity manifest.Gate manifest.Commit manifest.Revision}.tar.gz"
        let bundlePath = Path.Combine(directory, name)

        let entries: Bundle.Entry list =
            { Path = Schema.ManifestEntry
              Content = Bundle.FromBytes manifestBytes }
            :: (items |> List.map (fun item -> { Path = item.Digest.Path; Content = item.Content }))

        do! Files.createNew bundlePath (fun destination -> Bundle.write destination entries cancel)
        let! bundle = TaskResult.ofTask (Files.digestAs name bundlePath cancel)

        let reference =
            { SchemaVersion = Schema.Version
              Gate = manifest.Gate
              Commit = manifest.Commit
              Revision = manifest.Revision
              ManifestSha256 = (Files.digestBytes Verification.ManifestFile manifestBytes).Sha256
              Bundle = bundle
              Copies = []
              TrustedCommit = None }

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

/// Bundles the evidence of a gate at the checked-out commit into a new directory. The directory
/// appears only once the bundle has passed verification and the scan for sensitive data.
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

        let source: Contents.Source =
            { Root = workspace.Root
              Commit = commit
              SpecRef = $"refs/tags/{policy.SpecTag}" }

        let! committed = Contents.committed source policy cancel
        let directory = Path.Combine(workspace.Evidence, "runs", commit)
        let! items = Contents.items policy committed directory records.Runs records.Attestations
        let! manifest = buildManifest workspace gate request records committed items cancel

        let! record =
            Files.createDirectory destination (fun staging ->
                taskResult {
                    let! record = writeCollected staging manifest items cancel
                    do! checkCollected identity policy staging record cancel
                    return record
                })

        return { Directory = destination; Record = record }
    }
