namespace Leana.DiffFuzz

open System
open System.Threading
open System.Threading.Tasks

type RunnerConfig =
    { /// The LiteSVM runner built from `runner/`.
      LiteSvmRunner: string
      /// The `dotnet` command that starts the native host.
      Dotnet: string
      Limits: ProcessLimits }

type RunnerError =
    | RunnerProcessFailed of ProcessError
    | RunnerExited of tool: string * exitCode: int * message: string
    | RunnerReplyMalformed of tool: string

/// Runs one compiled program on each target, over many inputs.
module Runners =

    [<Literal>]
    let private LiteSvmVariable = "LEANA_LITESVM_RUNNER"

    [<Literal>]
    let private NativeHostName = "native host"

    /// What a shell reports for a process killed by SIGILL, which `ud2` raises.
    [<Literal>]
    let private IllegalInstructionExit = 132

    let private defaultLimits: ProcessLimits =
        { Timeout = TimeSpan.FromMinutes 2.0
          MaxOutputBytes = 67_108_864 }

    /// Takes the runner's path from the environment. `ValueNone` if it is not set.
    let tryFromEnvironment () : RunnerConfig voption =
        match Environment.GetEnvironmentVariable LiteSvmVariable |> Option.ofObj with
        | Some path when path <> "" ->
            ValueSome
                { LiteSvmRunner = path
                  Dotnet = "dotnet"
                  Limits = defaultLimits }
        | Some _
        | None -> ValueNone

    let private toLines (inputs: byte array list) : string =
        inputs |> List.map (fun input -> Convert.ToHexStringLower input + "\n") |> String.concat ""

    /// Starts the LiteSVM runner once and reads its whole answer.
    let private askSvm
        (config: RunnerConfig)
        (arguments: string list)
        (input: string)
        (read: string -> 'T voption)
        (cancel: CancellationToken)
        : Task<Result<'T, RunnerError>> =
        task {
            let! reply = BoundedProcess.run config.Limits config.LiteSvmRunner arguments input cancel

            return
                match reply with
                | Error error -> Error(RunnerProcessFailed error)
                | Ok reply when reply.ExitCode <> ExitCode.Success ->
                    Error(RunnerExited(config.LiteSvmRunner, reply.ExitCode, reply.Errors))
                | Ok reply ->
                    match read reply.Output with
                    | ValueSome answer -> Ok answer
                    | ValueNone -> Error(RunnerReplyMalformed config.LiteSvmRunner)
        }

    /// Loads the file and runs it once per account content.
    let runSvm
        (config: RunnerConfig)
        (program: string)
        (accounts: byte array list)
        (cancel: CancellationToken)
        : Task<Result<SvmSession, RunnerError>> =
        let read = Replies.trySvmSession (accounts |> List.map _.Length)
        askSvm config [ program ] (toLines accounts) read cancel

    /// Deploys the file through loader v3.
    let deploySvm (config: RunnerConfig) (program: string) (cancel: CancellationToken) : Task<Result<Deployment, RunnerError>> =
        askSvm config [ program; "deploy" ] "" Replies.tryDeployment cancel

    /// Judges one native process: the inputs it answered, plus a trap if that is how it ended.
    let private readNative (inputs: byte array list) (reply: ProcessReply) : Result<NativeReply list, RunnerError> =
        match Replies.tryNativeReplies (inputs |> List.map _.Length) reply.Output with
        | ValueNone -> Error(RunnerReplyMalformed NativeHostName)
        | ValueSome replies ->
            match reply.ExitCode with
            | ExitCode.Success when replies.Length = inputs.Length -> Ok replies
            | IllegalInstructionExit when replies.Length < inputs.Length -> Ok(replies @ [ NativeTrapped ])
            | exitCode -> Error(RunnerExited(NativeHostName, exitCode, reply.Errors))

    /// Runs the library once per input buffer. A trap ends the process, so the inputs after it get a
    /// new one.
    let runNative (config: RunnerConfig) (library: string) (inputs: byte array list) (cancel: CancellationToken) =
        task {
            let arguments = [ typeof<RunnerConfig>.Assembly.Location; NativeHost.Command; library ]
            let mutable replies = []
            let mutable failure = ValueNone

            while failure.IsNone && replies.Length < inputs.Length do
                let remaining = List.skip replies.Length inputs
                let! reply = BoundedProcess.run config.Limits config.Dotnet arguments (toLines remaining) cancel

                match reply |> Result.mapError RunnerProcessFailed |> Result.bind (readNative remaining) with
                | Ok answered -> replies <- replies @ answered
                | Error error -> failure <- ValueSome error

            return
                match failure with
                | ValueSome error -> Error error
                | ValueNone -> Ok replies
        }
        : Task<Result<NativeReply list, RunnerError>>
