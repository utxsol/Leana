/// The harness must notice every kind of disagreement, and survive hostile child processes.
module Leana.DiffFuzz.Tests.HarnessTests

open System
open System.Diagnostics
open System.IO
open System.Runtime.InteropServices
open System.Threading
open System.Threading.Tasks
open Leana.LLIR
open Leana.LLIR.Tests.Fixtures
open Leana.DiffFuzz
open Leana.DiffFuzz.Tests.Harness
open Leana.DiffFuzz.Tests.Programs
open Xunit

let private limits milliseconds bytes : ProcessLimits =
    { Timeout = TimeSpan.FromMilliseconds(float milliseconds)
      MaxOutputBytes = bytes }

let private generous = limits 30_000 65_536

// ---- Child processes ----

[<Fact>]
let ``a child's output, errors and exit code are kept apart`` () : Task =
    task {
        let! reply = BoundedProcess.run generous "sh" [ "-c"; "cat; echo bad >&2; exit 3" ] "hello" CancellationToken.None
        Assert.Equal(Ok { ExitCode = 3; Output = "hello"; Errors = "bad\n" }, reply)
    }

[<Fact>]
let ``a child that hangs is killed at the time limit`` () : Task =
    task {
        let clock = Stopwatch.StartNew()
        let! reply = BoundedProcess.run (limits 300 100) "sleep" [ "60" ] "" CancellationToken.None
        Assert.Equal(Error(ProcessTimedOut("sleep", TimeSpan.FromMilliseconds 300.0)), reply)
        Assert.InRange(clock.Elapsed.TotalSeconds, 0.0, 20.0)
    }

[<Theory>]
[<InlineData("yes")>]
[<InlineData("yes >&2")>]
let ``a child that floods an output stream is stopped`` (command: string) : Task =
    task {
        let! reply = BoundedProcess.run (limits 30_000 4096) "sh" [ "-c"; command ] "" CancellationToken.None
        Assert.Equal(Error(ProcessOutputTooLarge("sh", 4096)), reply)
    }

[<Fact>]
let ``output of exactly the limit is accepted`` () : Task =
    task {
        let! reply = BoundedProcess.run (limits 30_000 5) "printf" [ "12345" ] "" CancellationToken.None
        Assert.Equal(Ok { ExitCode = 0; Output = "12345"; Errors = "" }, reply)
    }

[<Fact>]
let ``cancellation stops a child`` () : Task =
    task {
        use source = new CancellationTokenSource(200)
        let clock = Stopwatch.StartNew()

        let run () : Task =
            BoundedProcess.run generous "sleep" [ "60" ] "" source.Token

        let! _ = Assert.ThrowsAnyAsync<OperationCanceledException>(run)
        Assert.InRange(clock.Elapsed.TotalSeconds, 0.0, 20.0)
    }

[<Fact>]
let ``a missing tool and an ignored input are no exceptions`` () : Task =
    task {
        let! missing = BoundedProcess.run generous "/nonexistent/tool" [] "" CancellationToken.None

        match missing with
        | Error(ProcessNotStarted("/nonexistent/tool", _)) -> ()
        | other -> Assert.Fail $"{other}"

        let! deaf = BoundedProcess.run generous "true" [] (String('x', 1_000_000)) CancellationToken.None
        Assert.Equal(Ok { ExitCode = 0; Output = ""; Errors = "" }, deaf)
    }

// ---- Replies ----

[<Theory>]
[<InlineData("")>]
[<InlineData("loaded")>] // no line end
[<InlineData("loaded\n")>] // no reply
[<InlineData("loaded\nreturned 5 0102\nreturned 5 0102\n")>] // two replies
[<InlineData("loaded\nreturned 5 01\n")>] // too short
[<InlineData("loaded\nreturned 5 010203\n")>] // too long
[<InlineData("loaded\nreturned 5 01zz\n")>]
[<InlineData("loaded\nreturned 5 0102 \n")>]
[<InlineData("loaded\nreturned -5 0102\n")>]
[<InlineData("loaded\nreturned +5 0102\n")>]
[<InlineData("loaded\nreturned 18446744073709551616 0102\n")>]
[<InlineData("loaded\ncode 5\n")>]
[<InlineData("loaded\naborted 5 more\n")>]
[<InlineData("loaded\nsuccess 5 0102\n")>]
[<InlineData("returned 5 0102\n")>]
let ``malformed LiteSVM output is refused`` (output: string) =
    let lines = output.Split '\n'
    let both = [ for line in lines[1..] do if line <> "" then yield! [ "interpreter " + line; "jit " + line ] ]
    let ending = if output.EndsWith '\n' then "\n" else ""
    let paired = String.concat "\n" (lines[0] :: both) + ending
    Assert.StrictEqual(ValueNone, Replies.trySvmSession [ 2 ] paired)

/// Neither engine may be missing, doubled or out of order.
[<Theory>]
[<InlineData("interpreter aborted 7\n")>]
[<InlineData("jit aborted 7\n")>]
[<InlineData("jit aborted 7\ninterpreter aborted 7\n")>]
[<InlineData("jit aborted 7\njit aborted 7\n")>]
[<InlineData("interpreter aborted 7\ninterpreter aborted 7\n")>]
[<InlineData("aborted 7\naborted 7\n")>]
[<InlineData("interpreter aborted 7\njit aborted 7\njit aborted 7\n")>]
let ``a session without one reply per engine is refused`` (replies: string) =
    Assert.StrictEqual(ValueNone, Replies.trySvmSession [ 2 ] ("loaded\n" + replies))

[<Fact>]
let ``every LiteSVM reply is read`` () =
    let replies = [ "returned 5 0aFF"; "code 6 4294967296"; "aborted 7"; "faulted 8 some text" ]

    let parsed =
        [ SvmReturnedZero(5UL, [| 0x0Auy; 0xFFuy |])
          SvmReturnedCode(6UL, 0x100000000UL)
          SvmAborted 7UL
          SvmFaulted(8UL, "some text") ]

    // The JIT gives them in the opposite order, so a mix-up of the engines shows.
    let output =
        List.map2 (fun one other -> $"interpreter {one}\njit {other}\n") replies (List.rev replies)
        |> String.concat ""

    let expected =
        List.map2 (fun one other -> { Interpreter = one; Jit = other }) parsed (List.rev parsed)
        |> ProgramRan

    Assert.StrictEqual(ValueSome expected, Replies.trySvmSession [ 2; 2; 2; 2 ] ("loaded\n" + output))
    Assert.StrictEqual(ValueSome(ProgramRejected "bad file"), Replies.trySvmSession [ 2 ] "rejected bad file\n")

[<Theory>]
[<InlineData("returned 1 0 01")>]
[<InlineData("returned 1 0 0102\nreturned 1 0 0102\n")>]
[<InlineData("returned 1 0102\n")>]
[<InlineData("returned 1 x 0102\n")>]
[<InlineData("returned 1 0 0102 9\n")>]
[<InlineData("overran 1\n")>]
[<InlineData("trapped\n")>]
let ``malformed native output is refused`` (output: string) =
    Assert.StrictEqual(ValueNone, Replies.tryNativeReplies [ 2 ] output)

// ---- Comparison ----

let private account: byte array = [| 1uy; 2uy; 3uy; 4uy |]
let private input: byte array = SealevelInput.build account

/// The input buffer with one byte changed.
let private changedAt (offset: int) : byte array =
    let changed = Array.copy input
    changed[offset] <- changed[offset] ^^^ 0xFFuy
    changed

let private divergences svm native =
    Comparison.compare 10UL input { Interpreter = svm; Jit = svm } native
let private returnedZero = SvmReturnedZero(10UL, account)

let private is (expected: Divergence list) (actual: Divergence list) : unit = Assert.StrictEqual(expected, actual)

[<Fact>]
let ``equal runs have no divergence`` () =
    divergences returnedZero (NativeReturned(0UL, 0L, input)) |> is []
    divergences (SvmReturnedCode(10UL, 7UL)) (NativeReturned(7UL, 0L, input)) |> is []
    divergences (SvmAborted 10UL) NativeTrapped |> is []

[<Fact>]
let ``every difference is reported`` () =
    let dataAt offset = changedAt (SealevelInput.DataOffset + offset)
    let last = account.Length - 1
    divergences returnedZero (NativeReturned(0UL, 0L, dataAt 0)) |> is [ OutputDiffers(0, 1uy, 0xFEuy) ]
    divergences returnedZero (NativeReturned(0UL, 0L, dataAt last)) |> is [ OutputDiffers(last, 4uy, 0xFBuy) ]
    divergences returnedZero (NativeReturned(0UL, 0L, changedAt 0)) |> is [ InputCorrupted 0 ]
    let behind = SealevelInput.DataOffset + account.Length
    divergences returnedZero (NativeReturned(0UL, 0L, changedAt behind)) |> is [ InputCorrupted behind ]
    divergences returnedZero (NativeReturned(0UL, 8L, input)) |> is [ RegionMoved 8L ]
    divergences (SvmReturnedCode(1UL, 7UL)) (NativeReturned(7UL, -1L, input)) |> is [ RegionMoved -1L ]
    divergences (SvmReturnedZero(11UL, account)) (NativeReturned(0UL, 0L, input)) |> is [ CuAboveClaim(11UL, 10UL) ]
    divergences (SvmAborted 11UL) NativeTrapped |> is [ CuAboveClaim(11UL, 10UL) ]

[<Fact>]
let ``different outcomes never agree`` () =
    let differs svm native =
        divergences svm native |> is [ OutcomeDiffers(svm, native) ]

    let zero, seven = NativeReturned(0UL, 0L, input), NativeReturned(7UL, 0L, input)
    differs returnedZero seven
    differs returnedZero NativeTrapped
    differs returnedZero NativeOverran
    differs (SvmReturnedCode(1UL, 7UL)) zero
    differs (SvmReturnedCode(1UL, 8UL)) seven
    // Equal in the low 32 bits only.
    differs (SvmReturnedCode(1UL, 7UL)) (NativeReturned(0x100000007UL, 0L, input))
    differs (SvmAborted 1UL) zero
    differs (SvmFaulted(1UL, "access violation")) NativeTrapped
    differs (SvmFaulted(1UL, "access violation")) zero

[<Fact>]
let ``engines that disagree are reported, and each is compared`` () =
    let native = NativeReturned(0UL, 0L, input)
    let compare interpreter jit = Comparison.compare 10UL input { Interpreter = interpreter; Jit = jit } native
    let cheaper = SvmReturnedZero(9UL, account)
    compare returnedZero cheaper |> is [ EnginesDiffer(returnedZero, cheaper) ]
    let wrong = SvmReturnedCode(10UL, 7UL)
    compare wrong returnedZero |> is [ EnginesDiffer(wrong, returnedZero); OutcomeDiffers(wrong, native) ]
    compare returnedZero wrong |> is [ EnginesDiffer(returnedZero, wrong); OutcomeDiffers(wrong, native) ]

// ---- Whole runs that must fail ----

let private adding (literal: uint64) : Module =
    computing "adding" 1 1 [] (fun body inputs ->
        [ body.Define(fun result -> Binary(result, Alu64, Add, inputs[0], lit literal)) ])

let private runBuild (built: DualBuild) accounts =
    DualTarget.run (config ()) built accounts CancellationToken.None

[<Fact>]
let ``two different programs are told apart`` () : Task =
    task {
        do!
            withDirectory (fun one ->
                withDirectory (fun two ->
                    task {
                        let! first = build one (adding 1UL)
                        let! second = build two (adding 2UL)
                        let mixed = { first with NativeLibrary = second.NativeLibrary }
                        let! runs = runBuild mixed [ words [ 5UL; 0UL ] ]
                        let outcome = Assert.Single(orFail runs)
                        outcome.Divergences |> is [ OutputDiffers(8, 6uy, 7uy) ]
                    }))
    }

[<Fact>]
let ``a claim one unit too low is caught, and the true cost is exact`` () : Task =
    task {
        do!
            withDirectory (fun directory ->
                task {
                    let! built = build directory (adding 1UL)
                    let cost = built.Sbpf.WorstCaseCu
                    let claiming cu = { built with Sbpf = { built.Sbpf with WorstCaseCu = cu } }
                    let accounts = [ words [ 5UL; 0UL ] ]
                    let! exact = runBuild built accounts
                    let run = Assert.Single(orFail exact)
                    Assert.Empty run.Divergences
                    Assert.Equal(cost, Comparison.cuOf run.Svm.Interpreter)
                    let! low = runBuild (claiming (cost - 1UL)) accounts
                    let run = Assert.Single(orFail low)
                    run.Divergences |> is [ CuAboveClaim(cost, cost - 1UL) ]
                })
    }

[<Fact>]
let ``a native write past the input is caught`` () : Task =
    task {
        do!
            withDirectory (fun directory ->
                task {
                    let! built = build directory (adding 1UL)
                    // The program writes bytes 104 to 111 of a buffer that ends at 104.
                    let short = Array.zeroCreate<byte> (SealevelInput.DataOffset + 8)
                    let! replies = Runners.runNative (config ()) built.NativeLibrary [ short ] CancellationToken.None
                    Assert.Equal<NativeReply list>([ NativeOverran ], orFail replies)
                })
    }

[<Fact>]
let ``unsupported entries and small accounts are refused`` () : Task =
    task {
        do!
            withDirectory (fun directory ->
                task {
                    let returnsScalar = programOf "scalar" [ leaf 0 1 (fun _ parameters -> parameters[0]) ]
                    let! refused = DualTarget.build directory (validated returnsScalar) CancellationToken.None
                    Assert.Equal(Error EntryShapeUnsupported, Result.map ignore refused)
                    let large = programOf "large" [ entry 20_000 [] ignore ]
                    let! built = build directory large
                    let! tooSmall = runBuild built [ Array.zeroCreate 8 ]
                    let expected: Result<unit, DualError> = Error(AccountTooSmall(8, 20_096u))
                    Assert.Equal(expected, Result.map ignore tooSmall)
                })
    }

// ---- Deployment replies and the native entry ----

[<Fact>]
let ``a deployment reply is read`` () =
    Assert.StrictEqual(ValueSome Deployed, Replies.tryDeployment "deployed\n")
    Assert.StrictEqual(ValueSome(DeploymentRefused "some logs"), Replies.tryDeployment "rejected some logs\n")

[<Theory>]
[<InlineData("")>]
[<InlineData("deployed")>]
[<InlineData("deployed\ndeployed\n")>]
[<InlineData("deployed now\n")>]
[<InlineData("loaded\n")>]
let ``a malformed deployment reply is refused`` (output: string) =
    Assert.StrictEqual(ValueNone, Replies.tryDeployment output)

[<Theory>]
[<InlineData("libc.so.6")>]
[<InlineData("./program.so")>]
[<InlineData("")>]
let ``a path the system loader could search for is refused`` (path: string) =
    Assert.Equal(Error(ProgramPathNotAbsolute path), NativeEntry.load path |> Result.map ignore)

[<Fact>]
let ``a missing library and a missing export are errors, not exceptions`` () : Task =
    task {
        let load path = NativeEntry.load path |> Result.map ignore
        // A real library, without the export.
        let other = Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "libclrjit.so")
        Assert.Equal(Error(ProgramNotLoaded "/nonexistent.so"), load "/nonexistent.so")
        Assert.Equal(Error(EntryExportMissing "leana_entry"), load other)
        let! replies = Runners.runNative (config ()) other [ input ] CancellationToken.None

        match replies with
        | Error(RunnerExited(_, code, message)) ->
            Assert.Equal(ExitCode.NoResult, code)
            Assert.Contains("EntryExportMissing", message)
        | outcome -> Assert.Fail $"{outcome}"
    }

[<Fact>]
let ``a relative output directory still gives the native host a full path`` () : Task =
    task {
        do!
            withDirectory (fun directory ->
                task {
                    let relative = Path.GetRelativePath(Directory.GetCurrentDirectory(), directory)
                    let! built = build relative (adding 1UL)
                    Assert.True(Path.IsPathFullyQualified built.NativeLibrary, built.NativeLibrary)
                    let! runs = runBuild built [ words [ 5UL; 0UL ] ]
                    Assert.Empty((Assert.Single(orFail runs)).Divergences)
                })
    }
