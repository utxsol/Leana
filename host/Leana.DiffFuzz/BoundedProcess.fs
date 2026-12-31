namespace Leana.DiffFuzz

open System
open System.Diagnostics
open System.IO
open System.Threading
open System.Threading.Tasks

type ProcessLimits =
    { Timeout: TimeSpan
      /// Applies to standard output and standard error separately.
      MaxOutputBytes: int }

type ProcessReply =
    { ExitCode: int
      Output: string
      Errors: string }

type ProcessError =
    | ProcessNotStarted of tool: string * message: string
    | ProcessTimedOut of tool: string * TimeSpan
    | ProcessOutputTooLarge of tool: string * limit: int

/// Runs a child that may hang, flood its output or die, without letting it do that to the caller.
module BoundedProcess =

    [<Literal>]
    let private ChunkBytes = 65536

    /// Everything the stream holds, or `ValueNone` as soon as it holds more than `limit` bytes.
    let private readUpTo (limit: int) (stream: Stream) (cancel: CancellationToken) : Task<string voption> =
        task {
            use collected = new MemoryStream()
            let buffer = Array.zeroCreate<byte> ChunkBytes
            let mutable isOpen = true

            while isOpen && collected.Length <= int64 limit do
                let! count = stream.ReadAsync(buffer.AsMemory(), cancel)
                collected.Write(buffer, 0, count)
                isOpen <- count > 0

            return
                if collected.Length > int64 limit then
                    ValueNone
                else
                    ValueSome(Text.Encoding.UTF8.GetString(collected.ToArray()))
        }

    /// Reads one output stream, and stops a child that writes too much to it. Left alone, the child
    /// would block on the full pipe and keep its other stream open.
    let private readOrKill (child: Process) (limit: int) (stream: Stream) cancel : Task<string voption> =
        task {
            let! text = readUpTo limit stream cancel

            if text.IsNone then
                child.Kill true

            return text
        }

    /// A child that has heard enough may close its input early. Its reply shows whether that was right.
    let private writeInput (child: Process) (input: string) (cancel: CancellationToken) : Task<unit> =
        task {
            try
                do! child.StandardInput.WriteAsync(input.AsMemory(), cancel)
                child.StandardInput.Close()
            with :? IOException ->
                ()
        }

    let private converse (child: Process) (tool: string) limits input cancel : Task<Result<ProcessReply, ProcessError>> =
        task {
            let output = readOrKill child limits.MaxOutputBytes child.StandardOutput.BaseStream cancel
            let errors = readOrKill child limits.MaxOutputBytes child.StandardError.BaseStream cancel
            let written = writeInput child input cancel
            let! output = output
            let! errors = errors
            do! written

            match output, errors with
            | ValueSome output, ValueSome errors ->
                do! child.WaitForExitAsync cancel

                return
                    Ok
                        { ExitCode = child.ExitCode
                          Output = output
                          Errors = errors }
            | ValueNone, _
            | _, ValueNone -> return Error(ProcessOutputTooLarge(tool, limits.MaxOutputBytes))
        }

    let private startInfo (tool: string) (arguments: string list) : ProcessStartInfo =
        ProcessStartInfo(
            tool,
            arguments,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        )

    let private tryStart (tool: string) (arguments: string list) : Result<Process, ProcessError> =
        let child = new Process(StartInfo = startInfo tool arguments)

        try
            child.Start() |> ignore
            Ok child
        with :? ComponentModel.Win32Exception as failure ->
            child.Dispose()
            Error(ProcessNotStarted(tool, failure.Message))

    /// Cancellation by the caller raises `OperationCanceledException`; the limits give an `Error`.
    /// The child and its own children are gone when this returns, whatever the outcome.
    let run
        (limits: ProcessLimits)
        (tool: string)
        (arguments: string list)
        (input: string)
        (cancel: CancellationToken)
        : Task<Result<ProcessReply, ProcessError>> =
        task {
            match tryStart tool arguments with
            | Error error -> return Error error
            | Ok started ->
                use child = started
                use deadline = CancellationTokenSource.CreateLinkedTokenSource cancel
                deadline.CancelAfter limits.Timeout

                try
                    try
                        return! converse child tool limits input deadline.Token
                    with :? OperationCanceledException when not cancel.IsCancellationRequested ->
                        return Error(ProcessTimedOut(tool, limits.Timeout))
                finally
                    if not child.HasExited then
                        child.Kill true
        }
