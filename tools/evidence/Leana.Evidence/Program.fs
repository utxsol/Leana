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

  run      --class C --commit SHA                 run the policy's command and record it
  attest   --class C --statement F --report F     import an accepting statement and its report
  collect  --gate G --commit SHA --out DIR        bundle the evidence of the checked-out commit
  verify   --record DIR --bundle F                verify a bundle offline against tracked files
  publish  --record DIR --stores F --store NAME   send a collected bundle to one store
  fetch    --record DIR --stores F --store NAME --out F
                                                  recover and verify the copy in one store
  audit    --record DIR --stores F                recover and verify the copies in all stores
  approve  --gate G --commit SHA --record DIR --stores F
                                                  check all copies, then write audit/gates/

DIR for --record holds manifest.json and archive.json: a collected directory or audit/gates/G/SHA.
"""

type private Options = Map<string, string>

let rec private parseOptions (arguments: string list) (options: Options) : Result<Options, EvidenceError> =
    match arguments with
    | [] -> Ok options
    | name :: value :: rest when name.StartsWith("--", StringComparison.Ordinal) && not (options.ContainsKey name) ->
        parseOptions rest (options.Add(name, value))
    | unexpected :: _ -> Error(InvalidArgument $"unexpected or incomplete argument '{unexpected}'")

let private requireExactly (names: string list) (options: Options) : Result<unit, EvidenceError> =
    let missing = names |> List.filter (fun name -> not (options.ContainsKey name))
    let unknown = options.Keys |> Seq.except names |> List.ofSeq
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

let private collect (gate: string) (commit: string) (out: string) (cancel: CancellationToken) =
    taskResult {
        let! workspace, policy = openPolicy cancel
        let! collected = Collection.collect workspace policy gate commit (Path.GetFullPath out) cancel
        let bundle = collected.Record.Reference.Bundle
        return $"collected {bundle.Path}: {bundle.Bytes} bytes, sha256 {bundle.Sha256}"
    }

let private withStore (record: string) (stores: string) (name: string) (cancel: CancellationToken) =
    taskResult {
        let! gateRecord = Verification.readRecord record cancel
        let! available = Stores.load stores cancel
        let! store = Stores.select name available
        return gateRecord, store
    }

let private approve (gate: string) (commit: string) (record: string) (stores: string) (cancel: CancellationToken) =
    taskResult {
        let! root = Git.root (Directory.GetCurrentDirectory()) cancel
        let! available = Stores.load stores cancel
        let! destination = Approval.approve root record gate commit available cancel
        return $"evidence for gate {gate} is complete and recoverable; commit {destination}"
    }

type private CliCommand =
    { Options: string list
      Execute: Options -> CancellationToken -> TaskResult<string> }

let private verifyOffline (options: Options) (cancel: CancellationToken) : TaskResult<string> =
    taskResult {
        let! record = Verification.readRecord options["--record"] cancel
        let bundle = options["--bundle"]
        do! Verification.verify Bundle.standardLimits record bundle bundle cancel
        return $"verified {bundle} for gate {record.Manifest.Gate} at {record.Manifest.Commit}"
    }

let private publish (options: Options) (cancel: CancellationToken) : TaskResult<string> =
    taskResult {
        let! _, store = withStore options["--record"] options["--stores"] options["--store"] cancel
        do! Approval.publish options["--record"] cancel store
        return $"published to '{store.Name}' at {store.Location}"
    }

let private fetch (options: Options) (cancel: CancellationToken) : TaskResult<string> =
    taskResult {
        let! record, store = withStore options["--record"] options["--stores"] options["--store"] cancel
        let destination = Path.GetFullPath options["--out"]
        do! Approval.fetch record destination cancel store
        return $"recovered and verified {destination} from '{store.Name}'"
    }

let private audit (options: Options) (cancel: CancellationToken) : TaskResult<string> =
    taskResult {
        let! record = Verification.readRecord options["--record"] cancel
        let! stores = Stores.load options["--stores"] cancel
        let! copies = Approval.verifyCopies record stores cancel
        let names = copies |> List.map _.Store |> String.concat ", "
        return $"recovered and verified the copies in: {names}"
    }

let private commands: Map<string, CliCommand> =
    Map
        [ "run",
          { Options = [ "--class"; "--commit" ]
            Execute = fun options -> runClass options["--class"] options["--commit"] }
          "attest",
          { Options = [ "--class"; "--statement"; "--report" ]
            Execute = fun options -> attest options["--class"] options["--statement"] options["--report"] }
          "collect",
          { Options = [ "--gate"; "--commit"; "--out" ]
            Execute = fun options -> collect options["--gate"] options["--commit"] options["--out"] }
          "verify",
          { Options = [ "--record"; "--bundle" ]
            Execute = verifyOffline }
          "publish",
          { Options = [ "--record"; "--stores"; "--store" ]
            Execute = publish }
          "fetch",
          { Options = [ "--record"; "--stores"; "--store"; "--out" ]
            Execute = fetch }
          "audit",
          { Options = [ "--record"; "--stores" ]
            Execute = audit }
          "approve",
          { Options = [ "--gate"; "--commit"; "--record"; "--stores" ]
            Execute =
              fun options -> approve options["--gate"] options["--commit"] options["--record"] options["--stores"] } ]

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
            do! requireExactly command.Options options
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
    | AlreadyExists _
    | StoreUnavailable _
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
