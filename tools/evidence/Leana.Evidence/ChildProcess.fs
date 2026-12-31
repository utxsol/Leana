/// Runs child processes without a shell. Cancellation kills the whole process tree.
module Leana.Evidence.ChildProcess

open System.ComponentModel
open System.Diagnostics
open System.IO
open System.Text
open System.Threading
open System.Threading.Tasks

type Command =
    { Executable: string
      Arguments: string list
      Directory: string
      Environment: (string * string) list }

let display (command: Command) : string =
    String.concat " " (command.Executable :: command.Arguments)

let private startInfo (command: Command) : ProcessStartInfo =
    let info =
        ProcessStartInfo(
            command.Executable,
            command.Arguments,
            WorkingDirectory = command.Directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false
        )

    for name, value in command.Environment do
        info.Environment[name] <- value

    info

let private tryStart (child: Process) (command: Command) : Result<unit, EvidenceError> =
    try
        child.Start() |> ignore
        Ok()
    with :? Win32Exception as error ->
        Error(CommandUnavailable(command.Executable, error.Message))

let private complete (child: Process) (stdout: Stream) (stderr: Stream) (cancel: CancellationToken) : Task<int> =
    task {
        try
            child.StandardInput.Close()

            do!
                Task.WhenAll(
                    child.StandardOutput.BaseStream.CopyToAsync(stdout, cancel),
                    child.StandardError.BaseStream.CopyToAsync(stderr, cancel)
                )

            do! child.WaitForExitAsync cancel
            return child.ExitCode
        finally
            if not child.HasExited then
                child.Kill true
    }

/// Runs a command to completion with its output copied to the given streams.
let run (command: Command) (stdout: Stream) (stderr: Stream) (cancel: CancellationToken) : TaskResult<int> =
    task {
        use child = new Process(StartInfo = startInfo command)

        match tryStart child command with
        | Error error -> return Error error
        | Ok() ->
            let! exitCode = complete child stdout stderr cancel
            return Ok exitCode
    }

type Captured =
    { ExitCode: int
      Stdout: byte[]
      Stderr: string }

let capture (command: Command) (cancel: CancellationToken) : TaskResult<Captured> =
    task {
        use stdout = new MemoryStream()
        use stderr = new MemoryStream()
        let! result = run command stdout stderr cancel

        return
            result
            |> Result.map (fun exitCode ->
                { ExitCode = exitCode
                  Stdout = stdout.ToArray()
                  Stderr = Encoding.UTF8.GetString(stderr.ToArray()).Trim() })
    }

/// The standard output of a command that must succeed.
let output (command: Command) (cancel: CancellationToken) : TaskResult<byte[]> =
    taskResult {
        let! result = capture command cancel
        do! Check.require (result.ExitCode = 0) (CommandFailed(display command, result.ExitCode, result.Stderr))
        return result.Stdout
    }
