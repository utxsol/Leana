namespace Leana.DiffFuzz

open System
open System.Buffers
open System.Globalization

/// How one run ended in LiteSVM.
type SvmReply =
    /// The program returned 0, so its changes to the account were kept.
    | SvmReturnedZero of cu: uint64 * data: byte array
    /// The program returned this non-zero status, which discards its changes.
    | SvmReturnedCode of cu: uint64 * code: uint64
    /// The program called the `abort` syscall.
    | SvmAborted of cu: uint64
    /// Any other failure, such as an access violation. No correct program causes one.
    | SvmFaulted of cu: uint64 * reason: string

/// The same run on both engines of the pinned solana-sbpf. The runner fails unless Agave itself
/// counted one run by each.
type SvmRun = { Interpreter: SvmReply; Jit: SvmReply }

type SvmSession =
    | ProgramRejected of reason: string
    | ProgramRan of SvmRun list

/// What loader v3, with Agave's deploy-time checks, did with a program.
type Deployment =
    | Deployed
    | DeploymentRefused of logs: string

/// How one run ended natively.
type NativeReply =
    /// `regionOffset` is how far the returned region is from the one passed in, and `input` the
    /// buffer afterwards.
    | NativeReturned of status: uint64 * regionOffset: int64 * input: byte array
    /// Bytes outside the input buffer changed.
    | NativeOverran
    /// The process died from the `ud2` that `trap_abort` lowers to.
    | NativeTrapped

/// The line protocol between the harness and its two child processes.
///
/// Replies are untrusted: a program under test shares its process with the native host.
module Replies =

    [<Literal>]
    let private DeployedWord = "deployed"

    [<Literal>]
    let Loaded = "loaded"

    [<Literal>]
    let Rejected = "rejected"

    [<Literal>]
    let Returned = "returned"

    [<Literal>]
    let Overran = "overran"

    [<Literal>]
    let private EnginesPerInput = 2

    [<Literal>]
    let private InterpreterEngine = "interpreter"

    [<Literal>]
    let private JitEngine = "jit"

    [<Literal>]
    let private ReturnedCode = "code"

    [<Literal>]
    let private Aborted = "aborted"

    [<Literal>]
    let private Faulted = "faulted"

    let private tryUnsigned (text: string) : uint64 voption =
        match UInt64.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture) with
        | true, value -> ValueSome value
        | false, _ -> ValueNone

    let private trySigned (text: string) : int64 voption =
        match Int64.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture) with
        | true, value -> ValueSome value
        | false, _ -> ValueNone

    /// Accepts only whole bytes, and exactly `length` of them.
    let tryBytes (length: int) (text: string) : byte array voption =
        let bytes = Array.zeroCreate<byte> length
        let mutable consumed = 0
        let mutable written = 0
        let status = Convert.FromHexString(text.AsSpan(), bytes.AsSpan(), &consumed, &written)

        if status = OperationStatus.Done && consumed = text.Length && written = length then
            ValueSome bytes
        else
            ValueNone

    let private splitOnce (line: string) : string * string =
        match line.IndexOf ' ' with
        | -1 -> line, ""
        | position -> line.Substring(0, position), line.Substring(position + 1)

    /// Splits a reply into lines. Every line, the last one too, must be complete.
    let private completeLines (output: string) : string list voption =
        if output = "" then ValueSome []
        elif output.EndsWith '\n' then ValueSome(output.TrimEnd('\n').Split '\n' |> List.ofArray)
        else ValueNone

    let private trySvmReply (dataLength: int) (line: string) : SvmReply voption =
        let kind, rest = splitOnce line
        let cu, detail = splitOnce rest

        match kind, tryUnsigned cu with
        | Returned, ValueSome cu -> tryBytes dataLength detail |> ValueOption.map (fun data -> SvmReturnedZero(cu, data))
        | ReturnedCode, ValueSome cu -> tryUnsigned detail |> ValueOption.map (fun code -> SvmReturnedCode(cu, code))
        | Aborted, ValueSome cu when detail = "" -> ValueSome(SvmAborted cu)
        | Faulted, ValueSome cu -> ValueSome(SvmFaulted(cu, detail))
        | _ -> ValueNone

    /// One input's two lines, in this order.
    let private trySvmRun (dataLength: int) (lines: string list) : SvmRun voption =
        match lines |> List.map splitOnce with
        | [ InterpreterEngine, interpreter; JitEngine, jit ] ->
            match trySvmReply dataLength interpreter, trySvmReply dataLength jit with
            | ValueSome interpreter, ValueSome jit -> ValueSome { Interpreter = interpreter; Jit = jit }
            | _ -> ValueNone
        | _ -> ValueNone

    let private tryAll (parse: 'I -> 'L -> 'T voption) (expected: 'I list) (lines: 'L list) : 'T list voption =
        if expected.Length <> lines.Length then
            ValueNone
        else
            let parsed = List.map2 parse expected lines

            if parsed |> List.forall ValueOption.isSome then
                ValueSome(parsed |> List.map ValueOption.get)
            else
                ValueNone

    /// Reads a whole LiteSVM session over account data of the given lengths.
    let trySvmSession (dataLengths: int list) (output: string) : SvmSession voption =
        match completeLines output with
        | ValueSome [ line ] when fst (splitOnce line) = Rejected -> ValueSome(ProgramRejected(snd (splitOnce line)))
        | ValueSome(Loaded :: replies) -> 
            tryAll trySvmRun dataLengths (List.chunkBySize EnginesPerInput replies)
            |> ValueOption.map ProgramRan
        | ValueSome _
        | ValueNone -> ValueNone

    /// Reads the one line of a deployment.
    let tryDeployment (output: string) : Deployment voption =
        match completeLines output with
        | ValueSome [ line ] when line = DeployedWord -> ValueSome Deployed
        | ValueSome [ line ] when fst (splitOnce line) = Rejected ->
            ValueSome(DeploymentRefused(snd (splitOnce line)))
        | ValueSome _
        | ValueNone -> ValueNone

    let private tryNativeReply (inputLength: int) (line: string) : NativeReply voption =
        match line.Split ' ' with
        | [| Overran |] -> ValueSome NativeOverran
        | [| Returned; status; offset; input |] ->
            match tryUnsigned status, trySigned offset, tryBytes inputLength input with
            | ValueSome status, ValueSome offset, ValueSome input -> ValueSome(NativeReturned(status, offset, input))
            | _ -> ValueNone
        | _ -> ValueNone

    /// Reads the replies of a native host that answered the first of these inputs and maybe not the
    /// rest, because the program under test may have ended the process.
    let tryNativeReplies (inputLengths: int list) (output: string) : NativeReply list voption =
        match completeLines output with
        | ValueSome lines when lines.Length <= inputLengths.Length ->
            tryAll tryNativeReply (List.truncate lines.Length inputLengths) lines
        | ValueSome _
        | ValueNone -> ValueNone

    let formatReturned (status: uint64) (regionOffset: int64) (input: ReadOnlySpan<byte>) : string =
        $"{Returned} {status} {regionOffset} {Convert.ToHexStringLower input}"
