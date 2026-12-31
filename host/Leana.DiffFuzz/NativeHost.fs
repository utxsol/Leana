namespace Leana.DiffFuzz

open System
open System.IO
open System.Runtime.InteropServices
open System.Threading
open System.Threading.Tasks

/// The child process that runs one x86-64 program.
///
/// It has a process of its own because a program that traps, hangs or corrupts memory must not take
/// the harness with it.
module NativeHost =

    [<Literal>]
    let Command = "native-host"

    [<Literal>]
    let private MaxInputBytes = 1_048_576

    [<Literal>]
    let private GuardBytes = 4096

    [<Literal>]
    let private GuardByte = 0xA5uy


    let private isGuard (bytes: ReadOnlySpan<byte>) : bool = not (bytes.ContainsAnyExcept GuardByte)

    /// Runs the program on a copy of `input` that has guard bytes on both sides.
    let private invoke (entry: NativeEntry) (input: byte array) : string =
        // Pinned, so the address taken before the call is the one the program sees.
        let buffer = GC.AllocateUninitializedArray<byte>(input.Length + 2 * GuardBytes, pinned = true)
        Array.Fill(buffer, GuardByte)
        let region = buffer.AsSpan(GuardBytes, input.Length)
        input.AsSpan().CopyTo region
        let address = Marshal.UnsafeAddrOfPinnedArrayElement(buffer, GuardBytes)
        let result = entry.Invoke address
        let before = ReadOnlySpan<byte>(buffer, 0, GuardBytes)
        let after = ReadOnlySpan<byte>(buffer, GuardBytes + input.Length, GuardBytes)

        if isGuard before && isGuard after then
            Replies.formatReturned result.Status (int64 (result.Region - address)) (Span.op_Implicit region)
        else
            Replies.Overran

    let private tryInput (line: string) : byte array voption =
        if line.Length / 2 > MaxInputBytes then
            ValueNone
        else
            Replies.tryBytes (line.Length / 2) line

    let private answer
        (entry: NativeEntry)
        (input: TextReader)
        (output: TextWriter)
        (cancel: CancellationToken)
        : Task<int> =
        task {
            let mutable exitCode = ExitCode.Success
            let mutable isOpen = true

            while isOpen do
                match! input.ReadLineAsync cancel with
                | null -> isOpen <- false
                | line ->
                    match tryInput line with
                    | ValueSome bytes ->
                        do! output.WriteLineAsync((invoke entry bytes).AsMemory(), cancel)
                        // The next input may end the process.
                        do! output.FlushAsync cancel
                    | ValueNone ->
                        exitCode <- ExitCode.Usage
                        isOpen <- false

            return exitCode
        }

    /// Answers each hexadecimal input line with one reply line. Returns the process exit code.
    let run (library: string) (input: TextReader) (output: TextWriter) (cancel: CancellationToken) : Task<int> =
        task {
            match NativeEntry.load library with
            | Error error ->
                eprintfn $"leana-diff: {error}"
                return ExitCode.NoResult
            | Ok entry ->
                use entry = entry
                return! answer entry input output cancel
        }
