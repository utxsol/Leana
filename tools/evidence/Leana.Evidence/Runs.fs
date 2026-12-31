/// Records evidence for one commit: command runs as they happen, and attestations as they arrive.
/// Every class has its own directory, `<evidence>/runs/<commit>/<class>/`, so no log of another
/// commit or an earlier routine run can slip into it.
module Leana.Evidence.Runs

open System
open System.IO
open System.Text
open System.Threading

[<Literal>]
let EvidenceVariable = "LEANA_EVIDENCE_DIR"

type Workspace = { Root: string; Evidence: string }

let private environmentVariable (name: string) : string option =
    Environment.GetEnvironmentVariable name
    |> Option.ofObj
    |> Option.filter (fun value -> value <> "")

let openWorkspace (directory: string) (cancel: CancellationToken) : TaskResult<Workspace> =
    taskResult {
        let! root = Git.root directory cancel

        let evidence =
            environmentVariable EvidenceVariable
            |> Option.defaultValue (Path.Combine("artifacts", "evidence"))

        return
            { Root = root
              Evidence = Path.GetFullPath(Path.Combine(root, evidence)) }
    }

let classDirectory (workspace: Workspace) (commit: string) (evidenceClass: string) : string =
    Path.Combine(workspace.Evidence, "runs", commit, evidenceClass)

let private locate (executable: string) : Result<string, EvidenceError> =
    let candidates =
        (environmentVariable "PATH" |> Option.defaultValue "").Split Path.PathSeparator
        |> Seq.map (fun directory -> Path.Combine(directory, executable))

    match candidates |> Seq.tryFind File.Exists with
    | Some path -> Ok path
    | None -> Error(CommandUnavailable(executable, "it is not on PATH; run inside `nix develop`"))

let private recordTool (root: string) (cancel: CancellationToken) (tool: ToolPolicy) : TaskResult<ToolRecord> =
    taskResult {
        let! path = locate tool.Executable
        let! digest = TaskResult.ofTask (Files.digestAs tool.Name path cancel)

        let! version =
            ChildProcess.output
                { Executable = path
                  Arguments = tool.VersionArguments
                  Directory = root
                  Environment = [] }
                cancel

        return
            { Name = tool.Name
              Executable = tool.Executable
              Sha256 = digest.Sha256
              Version = Encoding.UTF8.GetString(version).Trim() }
    }

/// The tools of the policy as they are found on PATH here and now.
let toolchain (root: string) (tools: ToolPolicy list) (cancel: CancellationToken) : TaskResult<ToolRecord list> =
    tools |> TaskResult.traverse (recordTool root cancel)

let private splitCommand (evidence: CommandClass) : Result<string * string list, EvidenceError> =
    match evidence.Command with
    | executable :: arguments -> Ok(executable, arguments)
    | [] -> Error(InvalidArgument $"class '{evidence.Name}' has no command")

let private execute
    (workspace: Workspace)
    (directory: string)
    (evidence: CommandClass)
    (cancel: CancellationToken)
    : TaskResult<int> =
    task {
        use stdout = File.Create(Path.Combine(directory, Schema.StdoutFile))
        use stderr = File.Create(Path.Combine(directory, Schema.StderrFile))

        match splitCommand evidence with
        | Error error -> return Error error
        | Ok(executable, arguments) ->
            return!
                ChildProcess.run
                    { Executable = executable
                      Arguments = arguments
                      Directory = workspace.Root
                      Environment = [ EvidenceVariable, Path.Combine(directory, Schema.OutputsDirectory) ] }
                    stdout
                    stderr
                    cancel
    }

let digestOutputs (directory: string) (cancel: CancellationToken) : TaskResult<FileDigest list> =
    taskResult {
        let outputs = Path.Combine(directory, Schema.OutputsDirectory)
        let paths = Files.listRelative outputs
        let links = paths |> List.filter (fun path -> Files.isLink (Path.Combine(outputs, path)))
        let findings = links |> List.map (fun path -> $"output '{path}' is a link")
        do! Check.require findings.IsEmpty (MissingEvidence findings)

        return!
            paths
            |> TaskResult.traverse (fun path ->
                TaskResult.ofTask (Files.digestAs path (Path.Combine(outputs, path)) cancel))
    }

let private digestLog (directory: string) (file: string) (cancel: CancellationToken) : TaskResult<FileDigest> =
    TaskResult.ofTask (Files.digestAs file (Path.Combine(directory, file)) cancel)

let private createClassDirectory (directory: string) : Result<unit, EvidenceError> =
    if Directory.Exists directory then
        Error(AlreadyExists directory)
    else
        Directory.CreateDirectory directory |> ignore
        Ok()

/// Runs the policy's command for one class and records what happened. The record is written for a
/// failing command too, and withheld if the run changed the tree or moved HEAD.
let run
    (workspace: Workspace)
    (policy: Policy)
    (commit: string)
    (className: string)
    (cancel: CancellationToken)
    : TaskResult<RunRecord> =
    taskResult {
        let! evidence = Policy.commandClass className policy
        do! Git.requireAt workspace.Root commit cancel
        let! tools = toolchain workspace.Root policy.Tools cancel
        let directory = classDirectory workspace commit className
        do! createClassDirectory directory
        let startedAt = DateTimeOffset.UtcNow
        let! exitCode = execute workspace directory evidence cancel
        let finishedAt = DateTimeOffset.UtcNow
        do! Git.requireAt workspace.Root commit cancel
        let! stdout = digestLog directory Schema.StdoutFile cancel
        let! stderr = digestLog directory Schema.StderrFile cancel
        let! outputs = digestOutputs directory cancel

        let record: RunRecord =
            { SchemaVersion = Schema.Version
              Class = className
              Commit = commit
              Command = evidence.Command
              ExitCode = exitCode
              StartedAt = startedAt
              FinishedAt = finishedAt
              Toolchain = tools
              Stdout = stdout
              Stderr = stderr
              Outputs = outputs }

        do! Files.writeNew (Path.Combine(directory, Schema.RunFile)) (Json.serialize record) cancel
        return record
    }

let private requireStatement
    (commit: string)
    (className: string)
    (report: FileDigest)
    (statement: Attestation)
    : Result<unit, EvidenceError> =
    let invalid reason = InvalidDocument("the attestation", reason)

    [ statement.SchemaVersion = Schema.Version, invalid "unsupported schema version"
      statement.Class = className, invalid $"it is for class '{statement.Class}'"
      statement.Commit = commit, HeadMismatch(commit, statement.Commit)
      not (String.IsNullOrWhiteSpace statement.Author), invalid "it names no author"
      statement.Accepted, invalid "it is a rejection"
      statement.Report = report, invalid "it names a different report" ]
    |> List.tryPick (fun (holds, error) -> if holds then None else Some error)
    |> Option.map Error
    |> Option.defaultValue (Ok())

/// Imports an accepting statement together with the report whose digest it names.
let attest
    (workspace: Workspace)
    (policy: Policy)
    (className: string)
    (statementPath: string)
    (reportPath: string)
    (cancel: CancellationToken)
    : TaskResult<Attestation> =
    taskResult {
        let! _ = Policy.attestedClass className policy
        let! statement = Json.read<Attestation> statementPath cancel
        do! Git.requireAt workspace.Root statement.Commit cancel
        do! Check.require (File.Exists reportPath) (InvalidArgument $"{reportPath} does not exist")
        let! content = TaskResult.ofTask (File.ReadAllBytesAsync(reportPath, cancel))
        let reportName = FileInfo(reportPath).Name
        do! Check.require (content.Length > 0) (InvalidArgument $"{reportPath} is empty")
        do! Check.require (reportName <> Schema.AttestationFile) (InvalidArgument "the report needs another name")
        do! requireStatement statement.Commit className (Files.digestBytes reportName content) statement
        let directory = classDirectory workspace statement.Commit className
        do! createClassDirectory directory
        do! Files.writeNew (Path.Combine(directory, reportName)) content cancel
        do! Files.writeNew (Path.Combine(directory, Schema.AttestationFile)) (Json.serialize statement) cancel
        return statement
    }
