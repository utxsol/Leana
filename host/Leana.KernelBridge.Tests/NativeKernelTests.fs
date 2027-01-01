/// Tests of the native call itself, against the C stub.
module Leana.KernelBridge.Tests.NativeKernelTests

open System
open System.IO
open System.Runtime.InteropServices
open System.Threading.Tasks
open Leana.KernelBridge
open Leana.KernelBridge.Tests
open Leana.Wire
open Xunit

let private verifyNative (kernel: IKernel) (bytes: byte[]) : KernelVerdict =
    KernelFirewall.verifyNative (KernelDoubles.pair KernelDoubles.unreachable kernel) (FileBytes bytes)

/// The digest that the stub's ECHO command returns, computed here from what should have arrived.
let private expectedEcho (input: byte[]) (scratchLength: int) : uint32 =
    [ input
      BitConverter.GetBytes(uint64 input.Length)
      BitConverter.GetBytes(uint64 scratchLength) ]
    |> Array.concat
    |> Array.fold (fun digest value -> (digest ^^^ uint32 value) * 0x01000193u) 0x811C9DC5u

[<Theory>]
[<InlineData(4)>]
[<InlineData(63)>]
[<InlineData(64)>]
[<InlineData(100_003)>]
let ``every argument reaches the native function intact`` (length: int) =
    use kernel = StubLibrary.load ()
    let bytes = Array.init length (fun index -> byte (index * 7))
    "ECHO"B.CopyTo(bytes, 0)
    let expected = expectedEcho bytes (Invocation.requiredScratchWords kernel bytes)
    Assert.Equal(KernelStatus expected, KernelVerdict.status (verifyNative kernel bytes))

[<Fact>]
let ``the native scratch helper receives the four counts in order`` () =
    use kernel = StubLibrary.load ()
    let required = (kernel :> IKernel).RequiredScratchWords
    let none = required (0u, 0u, 0u, 0u)
    Assert.Equal(1_048_576u, required (UInt32.MaxValue, 0u, 0u, 0u) - none)
    Assert.Equal(2_097_152u, required (0u, UInt32.MaxValue, 0u, 0u) - none)
    Assert.Equal(4_194_304u, required (0u, 0u, UInt32.MaxValue, 0u) - none)
    Assert.Equal(262_144u, required (0u, 0u, 0u, UInt32.MaxValue) - none)

[<Fact>]
let ``every native status word is passed on unchanged`` () =
    use kernel = StubLibrary.load ()

    for code in Enum.GetValues<StatusCode>() do
        let status = KernelVerdict.status (verifyNative kernel (StubLibrary.request (uint32 code)))
        Assert.Equal(KernelStatus.ofCode code, status)

[<Fact>]
let ``an empty file can be passed to the native kernel`` () =
    use kernel = StubLibrary.load ()
    Assert.Equal(RejectedByKernel(KernelStatus 0x0999u), verifyNative kernel [||])

[<Fact>]
let ``concurrent native calls do not disturb each other`` () =
    use kernel = StubLibrary.load ()

    let mismatches =
        Array.Parallel.init 2_000 (fun index ->
            let status = 0x0100u + uint32 index
            verifyNative kernel (StubLibrary.request status) <> RejectedByKernel(KernelStatus status))
        |> Array.filter id

    Assert.Empty mismatches

[<Fact>]
let ``a missing library is an error value`` () =
    let path = StubLibrary.path + ".missing"

    match NativeKernel.load path with
    | Error error -> Assert.Equal(LibraryNotLoaded path, error)
    | Ok _ -> Assert.Fail "loaded a library that does not exist"

[<Fact>]
let ``a library without the kernel entry points is an error value`` () =
    // A real library of the running .NET runtime, given by its full path.
    let other = Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "libclrjit.so")

    match NativeKernel.load other with
    | Error error -> Assert.Equal(EntryPointMissing "Leana_Entry_Pulse_required_scratch_words", error)
    | Ok _ -> Assert.Fail "the JIT compiler has no kernel entry points"

[<Theory>]
[<InlineData("libc.so.6")>]
[<InlineData("./libleana_stub_kernel.so")>]
[<InlineData("")>]
let ``a path the system loader could search for is refused`` (path: string) =
    match NativeKernel.load path with
    | Error error -> Assert.Equal(LibraryPathNotAbsolute path, error)
    | Ok _ -> Assert.Fail $"loaded '{path}'"

[<Fact>]
let ``a length beyond the array never reaches native code`` () =
    use kernel = StubLibrary.load ()
    let entry = kernel :> IKernel
    let call () = entry.VerifyKcertBuffer([| 0uy |], 2un, [| 0u |], 1un) |> ignore
    Assert.Throws<ArgumentOutOfRangeException> call |> ignore

[<Fact>]
let ``a disposed kernel refuses calls instead of jumping into unloaded code`` () =
    let kernel = StubLibrary.load ()
    (kernel :> IDisposable).Dispose()
    let call () = verifyNative kernel [||] |> ignore
    Assert.Throws<ObjectDisposedException> call |> ignore

/// The two stand-ins really differ here, one of them in native code.
[<Fact>]
let ``a native kernel that diverges is caught`` () =
    use native = StubLibrary.load ()

    let verdict =
        KernelFirewall.verifyBoth
            (KernelDoubles.pair (KernelDoubles.returning 0x0405u) native)
            (FileBytes(StubLibrary.request 0u))

    Assert.Equal(RejectedByHost(ParityDivergence(KernelStatus 0x0405u, KernelStatus 0u)), verdict)
