module Leana.Evidence.Program

open System
open System.IO
open System.Threading

[<Literal>]
let private UsageExitCode = 2

[<Literal>]
let private CancelledExitCode = 130

let private usage: string =
    """usage: leana-evidence <command> [--option value]...

Collecting, in a clean checkout of the commit under test:
  run      --class C --commit SHA                 run the policy's command and record it
  attest   --class C --statement F --report F     import an accepting statement and its report
  collect  --gate G --commit SHA --revision N --out DIR [--corrects DIR --reason TEXT]
                                                  bundle and scan the evidence; a revision above 1
                                                  names the record it corrects and why
Accepting, where DIR for --record holds manifest.json and archive.json:
  upload   --record DIR --stores F --store NAME   send the bundle to one store as a candidate
  validate --record DIR --stores F --store NAME --reviewer NAME
                                                  fetch, verify and scan one copy; record the result
  record-approval --record DIR --stores F --by NAME --reference TEXT
                                                  after every independent validation passes, record approval
  publish  --record DIR --stores F --store NAME   make one candidate accepted and immutable
  approve  --record DIR --stores F                check all copies again and write audit/gates/

Afterwards, for a record in audit/gates/:
  audit    --record DIR --stores F                repeat every check of approve
  fetch    --record DIR --stores F --store NAME --out F
                                                  recover and verify the copy in one store
  verify   --record DIR --bundle F                verify a bundle offline
"""

type private Options = Map<string, string>

let rec private parseOptions (arguments: string list) (options: Options) : Result<Options, EvidenceError> =
    match arguments with
    | [] -> Ok options
    | name :: value :: rest when name.StartsWith("--", StringComparison.Ordinal) && not (options.ContainsKey name) ->
        parseOptions rest (options.Add(name, value))
    | unexpected :: _ -> Error(InvalidArgument $"unexpected or incomplete argument '{unexpected}'")

type private CliCommand =
    { Required: string list
      Optional: string list
      Execute: Options -> CancellationToken -> TaskResult<string> }

let private requireOptions (command: CliCommand) (options: Options) : Result<unit, EvidenceError> =
    let missing = command.Required |> List.filter (fun name -> not (options.ContainsKey name))
    let unknown = options.Keys |> Seq.except (command.Required @ command.Optional) |> List.ofSeq
    let faults = missing @ unknown
    Check.require faults.IsEmpty (InvalidArgument $"""missing or unknown options: {String.Join(", ", faults)}""")

let private openPolicy (cancel: CancellationToken) : TaskResult<Runs.Workspace * Policy> =
    taskResult {
        let! workspace = Runs.openWorkspace (Directory.GetCurrentDirectory()) cancel
        let! policy = Policy.read (Path.Combine(workspace.Root, Policy.RelativePath)) cancel
        return workspace, policy
    }

let private runClass (className: string) (commit: string) (cancel: CancellationToken) : TaskResult<string> =
    taskResult {
        let! workspace, policy = openPolicy cancel
        let! record = Runs.run workspace policy commit className cancel
        let directory = Runs.classDirectory workspace commit className
        let command = String.concat " " record.Command
        do! Check.require (record.ExitCode = 0) (CommandFailed(command, record.ExitCode, $"see {directory}"))
        return $"recorded {className}: exit 0, {record.Outputs.Length} outputs in {directory}"
    }

let private attest (className: string) (statement: string) (report: string) (cancel: CancellationToken) =
    taskResult {
        let! workspace, policy = openPolicy cancel
        let! item = Runs.attest workspace policy className statement report cancel
        return $"recorded {className}: accepted by {item.Author}"
    }

let private parseRevision (text: string) : Result<int, EvidenceError> =
    match Int32.TryParse text with
    | true, revision when revision >= Schema.FirstRevision -> Ok revision
    | _ -> Error(InvalidArgument $"'{text}' is not a revision number")

/// The correction named on the command line, taken from the earlier record itself.
let private readCorrection (options: Options) (cancel: CancellationToken) : TaskResult<Correction option> =
    taskResult {
        match options.TryFind "--corrects", options.TryFind "--reason" with
        | None, None -> return None
        | Some directory, Some reason ->
            let! earlier = Verification.readRecord directory cancel
            let reference = earlier.Reference
            let isSameSubject = reference.Gate = options["--gate"] && reference.Commit = options["--commit"]
            do! Check.require isSameSubject (InvalidArgument $"{directory} holds another gate or commit")

            return
                Some
                    { Revision = reference.Revision
                      BundleSha256 = reference.Bundle.Sha256
                      Reason = reason }
        | _ -> return! Error(InvalidArgument "--corrects and --reason belong together")
    }

let private collect (options: Options) (cancel: CancellationToken) : TaskResult<string> =
    taskResult {
        let! workspace, policy = openPolicy cancel
        let! revision = parseRevision options["--revision"]
        let! correction = readCorrection options cancel

        let request: Collection.Request =
            { Gate = options["--gate"]
              Commit = options["--commit"]
              Revision = revision
              Corrects = correction
              Destination = Path.GetFullPath options["--out"] }

        let! collected = Collection.collect workspace policy (Scan.currentIdentity ()) request cancel
        let bundle = collected.Record.Reference.Bundle
        return $"collected {bundle.Path}: {bundle.Bytes} bytes, sha256 {bundle.Sha256}"
    }

let private openSession
    (options: Options)
    (configuration: Stores.Configuration)
    (cancel: CancellationToken)
    : TaskResult<Approval.Session> =
    taskResult {
        let! root = Git.root (Directory.GetCurrentDirectory()) cancel

        let session: Approval.Session =
            { Root = root
              Directory = Path.GetFullPath options["--record"]
              Identity = Scan.currentIdentity ()
              Configuration = configuration }

        return session
    }

/// Runs an operation of the acceptance process against the configured stores.
let private withStores
    (work: Approval.Session -> Options -> CancellationToken -> TaskResult<string>)
    (options: Options)
    (cancel: CancellationToken)
    : TaskResult<string> =
    taskResult {
        let! configuration = Stores.load options["--stores"] cancel
        let! session = openSession options configuration cancel
        return! work session options cancel
    }

let private upload (session: Approval.Session) (options: Options) (cancel: CancellationToken) =
    taskResult {
        let! store = Approval.upload session options["--store"] cancel
        return $"uploaded a candidate to '{store.Name}' at {store.Location}"
    }

let private validate (session: Approval.Session) (options: Options) (cancel: CancellationToken) =
    taskResult {
        let! result = Approval.validate session options["--store"] options["--reviewer"] cancel
        let failure = WrongBundleState(result.Store, $"the recorded validation failed: {result.Detail}")
        do! Check.require result.Passed failure
        return $"validated the copy in '{result.Store}': sha256 {result.BundleSha256}"
    }

let private recordApproval (session: Approval.Session) (options: Options) (cancel: CancellationToken) =
    taskResult {
        let approver = options["--by"]
        do! Approval.recordApproval session approver options["--reference"] cancel
        return $"recorded the approval by {approver}"
    }

let private publish (session: Approval.Session) (options: Options) (cancel: CancellationToken) =
    taskResult {
        let! store = Approval.publish session options["--store"] cancel
        return $"published: the copy in '{store.Name}' is accepted and immutable"
    }

let private approve (session: Approval.Session) (_: Options) (cancel: CancellationToken) =
    taskResult {
        let! destination = Approval.approve session cancel
        return $"the evidence is complete, accepted and recoverable; commit {destination}"
    }

let private audit (session: Approval.Session) (_: Options) (cancel: CancellationToken) =
    taskResult {
        let! copies = Approval.audit session cancel
        let names = copies |> List.map _.Store |> String.concat ", "
        return $"every check passes again; intact and immutable copies in: {names}"
    }

let private fetch (session: Approval.Session) (options: Options) (cancel: CancellationToken) =
    taskResult {
        let! record = Verification.readRecord session.Directory cancel
        let! store = Stores.select session.Configuration.Stores options["--store"]
        let destination = Path.GetFullPath options["--out"]
        do! Approval.fetch record store destination cancel
        return $"recovered {destination} from '{store.Name}'; it matches its manifest and reference"
    }

let private verifyOffline (options: Options) (cancel: CancellationToken) : TaskResult<string> =
    taskResult {
        let! record = Verification.readRecord options["--record"] cancel
        let bundle = options["--bundle"]
        do! Verification.verify Bundle.standardLimits record bundle bundle cancel
        let subject = $"gate '{record.Manifest.Gate}' at {record.Manifest.Commit}"
        return $"{bundle} matches the manifest and reference for {subject}; this does not accept the gate"
    }

let private command (required: string list) (execute: Options -> CancellationToken -> TaskResult<string>) : CliCommand =
    { Required = required
      Optional = []
      Execute = execute }

let private commands: Map<string, CliCommand> =
    let onStores options work = command ("--record" :: "--stores" :: options) (withStores work)

    Map
        [ "run", command [ "--class"; "--commit" ] (fun options -> runClass options["--class"] options["--commit"])
          "attest",
          command [ "--class"; "--statement"; "--report" ] (fun options ->
              attest options["--class"] options["--statement"] options["--report"])
          "collect",
          { command [ "--gate"; "--commit"; "--revision"; "--out" ] collect with
              Optional = [ "--corrects"; "--reason" ] }
          "upload", onStores [ "--store" ] upload
          "validate", onStores [ "--store"; "--reviewer" ] validate
          "record-approval", onStores [ "--by"; "--reference" ] recordApproval
          "publish", onStores [ "--store" ] publish
          "approve", onStores [] approve
          "audit", onStores [] audit
          "fetch", onStores [ "--store"; "--out" ] fetch
          "verify", command [ "--record"; "--bundle" ] verifyOffline ]

let private dispatch (arguments: string list) (cancel: CancellationToken) : TaskResult<string> =
    taskResult {
        let name, rest =
            match arguments with
            | name :: rest -> name, rest
            | [] -> "", []

        match commands.TryFind name with
        | None -> return! Error(InvalidArgument usage)
        | Some command ->
            let! options = parseOptions rest Map.empty
            do! requireOptions command options
            return! command.Execute options cancel
    }

let private exitCodeOf (error: EvidenceError) : int =
    match error with
    | InvalidArgument _ -> UsageExitCode
    | InvalidDocument _
    | DirtyTree _
    | HeadMismatch _
    | CommandFailed _
    | CommandUnavailable _
    | MissingEvidence _
    | RejectedBundle _
    | SensitiveData _
    | AlreadyExists _
    | StoreUnavailable _
    | WrongBundleState _
    | GateNotApprovable _ -> 1

let private execute (arguments: string list) : Tasks.Task<int> =
    task {
        use source = new CancellationTokenSource()

        use _ =
            Console.CancelKeyPress.Subscribe(fun (pressed: ConsoleCancelEventArgs) ->
                pressed.Cancel <- true
                source.Cancel())

        try
            match! dispatch arguments source.Token with
            | Ok message ->
                printfn $"{message}"
                return 0
            | Error error ->
                eprintfn $"error: {EvidenceError.describe error}"
                return exitCodeOf error
        with :? OperationCanceledException ->
            eprintfn "cancelled"
            return CancelledExitCode
    }

[<EntryPoint>]
let entryPoint (arguments: string array) : int =
    (execute (List.ofArray arguments)).GetAwaiter().GetResult()
