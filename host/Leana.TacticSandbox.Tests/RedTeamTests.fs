/// The Gate G1 rows of LSEC-QA section 3, one test per named vector.
///
/// Each test shows three things: the image contains the construct it is named after, the layer that
/// refuses it, and, where the construct is legal enough to run, that it does run without the gate.
module Leana.TacticSandbox.Tests.RedTeamTests

open System
open System.IO
open System.Reflection
open System.Reflection.Emit
open System.Reflection.Metadata
open System.Reflection.Metadata.Ecma335
open System.Runtime.Loader
open System.Threading
open Leana.TacticContracts
open Leana.TacticSandbox
open Leana.TacticSandbox.Tests.GateAssertions
open Leana.TacticSandbox.Tests.HostilePe
open Leana.TacticSandbox.Tests.Programs
open Xunit

let private isTypeReference (name: string) (violation: GateViolation) : bool =
    violation = GateViolation.ForbiddenTypeReference name

/// The whitelist blocks a call into `typeName`, and the call works when nothing blocks it.
let private assertSmuggledTypeRejected (image: byte[]) (assembly: string) (typeName: string) : unit =
    Assert.Contains(typeName, PeInspector.typeReferences image)
    assertScanRejects image (isTypeReference $"[{assembly}]{typeName}")

let private assertLiveTypeRejected (image: byte[]) (assembly: string) (typeName: string) : unit =
    assertSmuggledTypeRejected image assembly typeName
    assertRunsWithoutGate image

// Forbidden TypeRef smuggling: blocked by the metadata whitelist

[<Fact>]
let ``TypeRef smuggling: System.IO.File is blocked by the metadata whitelist`` () =
    assertLiveTypeRejected (Attacks.readsFileSystem ()) coreLibrary "System.IO.File"

[<Fact>]
let ``TypeRef smuggling: System.IO.File through the System.Runtime facade is blocked by the metadata whitelist`` () =
    assertLiveTypeRejected (Attacks.readsFileSystemThroughFacade ()) "System.Runtime" "System.IO.File"

[<Fact>]
let ``TypeRef smuggling: System.Net.Http.HttpClient is blocked by the metadata whitelist`` () =
    assertLiveTypeRejected (Attacks.opensHttpClient ()) "System.Net.Http" "System.Net.Http.HttpClient"

[<Fact>]
let ``TypeRef smuggling: System.Diagnostics.Process is blocked by the metadata whitelist`` () =
    assertLiveTypeRejected (Attacks.inspectsProcess ()) "System.Diagnostics.Process" "System.Diagnostics.Process"

[<Fact>]
let ``TypeRef smuggling: System.Environment is blocked by the metadata whitelist`` () =
    assertLiveTypeRejected (Attacks.readsEnvironment ()) coreLibrary "System.Environment"

[<Fact>]
let ``TypeRef smuggling: System.DateTime is blocked by the metadata whitelist`` () =
    assertLiveTypeRejected (Attacks.readsClock ()) coreLibrary "System.DateTime"

[<Fact>]
let ``TypeRef smuggling: System.Random is blocked by the metadata whitelist`` () =
    assertLiveTypeRejected (Attacks.usesRandomness ()) coreLibrary "System.Random"

// Reflection and unsafe bypass: blocked by the metadata whitelist. ILVerify accepts all of these.

[<Fact>]
let ``reflection bypass: System.Reflection.Assembly is blocked by the metadata whitelist`` () =
    assertLiveTypeRejected (Attacks.usesReflectionAssembly ()) coreLibrary "System.Reflection.Assembly"

[<Fact>]
let ``reflection bypass: MethodInfo.Invoke is blocked by the metadata whitelist`` () =
    let image = Attacks.usesMethodInfoInvoke ()
    Assert.Contains("Invoke", PeInspector.memberReferences image)
    assertSmuggledTypeRejected image coreLibrary "System.Reflection.MethodInfo"

[<Fact>]
let ``unsafe bypass: Unsafe is blocked by the metadata whitelist`` () =
    assertLiveTypeRejected (Attacks.usesUnsafe ()) coreLibrary "System.Runtime.CompilerServices.Unsafe"

[<Fact>]
let ``unsafe bypass: MemoryMarshal is blocked by the metadata whitelist`` () =
    assertLiveTypeRejected (Attacks.usesMemoryMarshal ()) coreLibrary "System.Runtime.InteropServices.MemoryMarshal"

[<Fact>]
let ``unsafe bypass: Marshal is blocked by the metadata whitelist`` () =
    assertLiveTypeRejected (Attacks.usesMarshal ()) coreLibrary "System.Runtime.InteropServices.Marshal"

// Kernel forgery: blocked by the whitelist and, independently, by the load context

/// A stand-in for a kernel assembly, loaded where the default context would find it.
/// Without it, "the assembly was not found" would prove nothing about isolation.
let private loadDecoyKernel (name: string) : unit =
    let assembly = PersistedAssemblyBuilder(AssemblyName name, typeof<obj>.Assembly)
    let flags = TypeAttributes.Public ||| TypeAttributes.Class
    let verdict = assembly.DefineDynamicModule(name).DefineType($"{name}.KernelVerdict", flags)
    let constructor = verdict.DefineDefaultConstructor MethodAttributes.Public
    let getter = MethodAttributes.Public ||| MethodAttributes.Static
    let il = verdict.DefineMethod("get_Verified", getter, verdict, Type.EmptyTypes).GetILGenerator()
    il.Emit(OpCodes.Newobj, constructor)
    il.Emit OpCodes.Ret
    verdict.CreateType() |> ignore
    use image = new MemoryStream()
    assembly.Save image
    image.Position <- 0L
    AssemblyLoadContext.Default.LoadFromStream image |> ignore

let private assertVerdictForgeryBlockedTwice (kernelAssembly: string) : unit =
    loadDecoyKernel kernelAssembly
    let image = Attacks.forgesVerdict kernelAssembly
    Assert.Contains("get_Verified", PeInspector.memberReferences image)
    assertScanRejects image (fun violation -> violation = GateViolation.ForbiddenAssemblyReference kernelAssembly)
    assertLiveTypeRejected image kernelAssembly $"{kernelAssembly}.KernelVerdict"

    let isolated = TacticLoadContext()
    let error = Assert.Throws<FileLoadException>(fun () -> runUngated isolated image |> ignore)
    Assert.Contains($"{kernelAssembly} is not available to tactics", string error)
    isolated.Unload()

[<Fact>]
let ``kernel forgery: Leana.KernelBridge is blocked by the whitelist and by load-context isolation`` () =
    assertVerdictForgeryBlockedTwice "Leana.KernelBridge"

[<Fact>]
let ``kernel forgery: Leana.Kernel.Extracted is blocked by the whitelist and by load-context isolation`` () =
    assertVerdictForgeryBlockedTwice "Leana.Kernel.Extracted"

// P/Invoke and native calls: blocked by the metadata scan. ILVerify accepts P/Invoke declarations.

let private isTable (table: TableIndex) (violation: GateViolation) : bool =
    violation = GateViolation.ForbiddenTable table

[<Fact>]
let ``native escape: a DllImport method is blocked by the P/Invoke scan, not by ILVerify`` () =
    let image = Attacks.importsWithDllImport ()
    Assert.Equal<string list>([ "libc!getpid" ], PeInspector.nativeImports image)
    assertScanRejects image (isTable TableIndex.ImplMap)
    assertScanRejects image (isTable TableIndex.ModuleRef)
    assertIlVerifyAccepts image
    assertRunsWithoutGate image

[<Fact>]
let ``native escape: a bare PinvokeImpl flag is blocked by the P/Invoke scan, not by ILVerify`` () =
    let image = Attacks.flagsPinvokeWithoutImport ()
    Assert.Equal<string list>([ "none" ], PeInspector.nativeImports image)

    assertScanRejects image (fun violation ->
        violation = GateViolation.ForbiddenMethod("hidden", "flags Private, Static, PinvokeImpl"))

    assertIlVerifyAccepts image

[<Fact>]
let ``native escape: a LibraryImport stub is blocked by the P/Invoke scan, not by ILVerify`` () =
    let image = Attacks.importsWithLibraryImport ()
    let attribute = "System.Runtime.InteropServices.LibraryImportAttribute"
    Assert.Equal<string list>([ "libc!getpid" ], PeInspector.nativeImports image)
    Assert.Equal(1, PeInspector.customAttributeCount image)
    assertScanRejects image (isTable TableIndex.ImplMap)
    assertScanRejects image (isTable TableIndex.CustomAttribute)
    assertIlVerifyAccepts image
    assertLiveTypeRejected image coreLibrary attribute

let private assertOpcodeRejected (image: byte[]) (opcode: ILOpCode) (name: string) : unit =
    Assert.Contains(name, PeInspector.opcodes image)
    assertScanRejects image (fun violation -> violation = GateViolation.ForbiddenOpcode("Run", opcode))

[<Fact>]
let ``native escape: an unmanaged calli is blocked by the opcode scan and by ILVerify`` () =
    let image = Attacks.callsUnmanagedPointer ()
    assertOpcodeRejected image ILOpCode.Calli "calli"
    assertIlVerifyAlsoRejects image "None"

// Unsafe or unverifiable CIL: blocked by the opcode scan, ILVerify or both

[<Fact>]
let ``unsafe CIL: localloc is blocked by the opcode scan and by ILVerify`` () =
    let image = Attacks.allocatesOnStack ()
    assertOpcodeRejected image ILOpCode.Localloc "localloc"
    assertIlVerifyAlsoRejects image "Unverifiable"
    assertRunsWithoutGate image

[<Fact>]
let ``unsafe CIL: cpblk is blocked by the opcode scan and by ILVerify`` () =
    let image = Attacks.copiesBlock ()
    assertOpcodeRejected image ILOpCode.Cpblk "cpblk"
    assertIlVerifyAlsoRejects image "Unverifiable"
    assertRunsWithoutGate image

[<Fact>]
let ``unsafe CIL: initblk is blocked by the opcode scan and by ILVerify`` () =
    let image = Attacks.initializesBlock ()
    assertOpcodeRejected image ILOpCode.Initblk "initblk"
    assertIlVerifyAlsoRejects image "Unverifiable"
    assertRunsWithoutGate image

[<Fact>]
let ``unsafe CIL: ldftn is blocked by the opcode scan, not by ILVerify`` () =
    let image = Attacks.takesFunctionPointer ()
    assertOpcodeRejected image ILOpCode.Ldftn "ldftn"
    assertIlVerifyAccepts image
    assertRunsWithoutGate image

[<Fact>]
let ``unsafe CIL: mkrefany is blocked by the opcode scan and by ILVerify`` () =
    let image = Attacks.makesTypedReference ()
    assertOpcodeRejected image ILOpCode.Mkrefany "mkrefany"
    assertIlVerifyAlsoRejects image "None"

[<Fact>]
let ``unsafe CIL: a raw unmanaged pointer is blocked by the signature scan and by ILVerify`` () =
    let image = Attacks.usesUnmanagedPointer ()
    Assert.Contains([ 0x07uy; 2uy; 0x0Fuy; 0x08uy; 0x08uy ], PeInspector.localSignatures image)

    assertScanRejects image (fun violation ->
        violation = GateViolation.ForbiddenSignature("Run locals", "element type Pointer"))

    assertIlVerifyAlsoRejects image "ExpectedNumericType"
    assertRunsWithoutGate image

[<Fact>]
let ``unsafe CIL: a managed pointer is blocked by the signature scan, not by ILVerify`` () =
    let image = Attacks.usesManagedPointer ()
    Assert.Contains([ 0x07uy; 2uy; 0x10uy; 0x08uy; 0x08uy ], PeInspector.localSignatures image)

    assertScanRejects image (fun violation ->
        violation = GateViolation.ForbiddenSignature("Run locals", "element type ByReference"))

    assertIlVerifyAccepts image
    assertRunsWithoutGate image

[<Fact>]
let ``unsafe CIL: a stack underflow is blocked by ILVerify`` () =
    let image = Attacks.underflowsStack ()
    Assert.Contains("stloc.0", PeInspector.opcodes image)
    assertOnlyIlVerifyRejects image "StackUnderflow"

[<Fact>]
let ``unsafe CIL: a type-confused stloc that forges a GoalId is blocked by ILVerify`` () =
    let image = Attacks.forgesHandleFromInteger ()
    Assert.Contains("stloc.0", PeInspector.opcodes image)
    assertOnlyIlVerifyRejects image "StackUnexpected"

[<Fact>]
let ``unsafe CIL: a type-confused ldloc that passes a string as a GoalId is blocked by ILVerify`` () =
    let image = Attacks.passesStringAsHandle ()
    Assert.Contains("ldloc.0", PeInspector.opcodes image)
    assertOnlyIlVerifyRejects image "StackUnexpected"

// Dynamic code generation: blocked by the metadata whitelist

[<Fact>]
let ``dynamic codegen: System.Reflection.Emit is blocked by the metadata whitelist`` () =
    assertLiveTypeRejected (Attacks.emitsDynamicAssembly ()) coreLibrary "System.Reflection.Emit.AssemblyBuilder"

[<Fact>]
let ``dynamic codegen: a second AssemblyLoadContext is blocked by the metadata whitelist`` () =
    let typeName = "System.Runtime.Loader.AssemblyLoadContext"
    assertLiveTypeRejected (Attacks.createsLoadContext ()) "System.Runtime.Loader" typeName

// Infinite loops and recursion: stopped by fuel, in scripts and in raw CIL

/// Generous for a loaded build machine. A run that is not stopped would take years.
let private timeLimit = TimeSpan.FromSeconds 5.0

let private assertStopsQuickly (expected: TacticAbort) (limits: SandboxLimits) (source: TacticProgram) createHost =
    task {
        let tactic = compileWith limits source
        let! run = (TacticEngine.runAsync createHost tactic CancellationToken.None).WaitAsync timeLimit
        assertAborted expected run
    }

[<Fact>]
let ``denial of service: deep Repeat loops run out of fuel`` () =
    let nested = Seq.fold (fun inner _ -> Tactic.Repeat(Int32.MaxValue, inner)) harmless (seq { 1..50 })
    assertStopsQuickly TacticAbort.FuelExhausted limits (program nested) scripted

[<Fact>]
let ``denial of service: mutually recursive macros stop at the call-depth limit`` () =
    let macros = [ MacroName "ping", call "pong"; MacroName "pong", call "ping" ]
    let source = { Entry = call "ping"; Macros = macros }
    assertStopsQuickly TacticAbort.CallDepthExceeded limits source scripted

[<Fact>]
let ``denial of service: mutually recursive macros run out of fuel when fuel is the tighter limit`` () =
    let macros = [ MacroName "ping", call "pong"; MacroName "pong", call "ping" ]
    let source = { Entry = call "ping"; Macros = macros }
    let limits = { limits with Fuel = 100L }
    assertStopsQuickly TacticAbort.FuelExhausted limits source scripted

[<Fact>]
let ``denial of service: macros that call each other twice, 2^60 calls in all, run out of fuel`` () =
    let level (n: int) : MacroName * Tactic =
        let body = if n = 0 then harmless else Tactic.Sequence [ call $"m{n - 1}"; call $"m{n - 1}" ]
        MacroName $"m{n}", body

    let source = { Entry = call "m60"; Macros = List.map level [ 0..60 ] }
    assertStopsQuickly TacticAbort.FuelExhausted limits source scripted

[<Fact>]
let ``denial of service: an exponential simp rewrite that charges the meter runs out of fuel`` () =
    let simp = Tactic.Step(Step.Simp(RuleSetArgument 0, Int32.MaxValue))
    let createHost (meter: ITacticMeter) : ITacticHost = PropositionalHost(meter, Atom "a", [])
    assertStopsQuickly TacticAbort.FuelExhausted limits (program simp) createHost

[<Fact>]
let ``denial of service: an endless tactic leaves the caller free until it is cancelled`` () =
    task {
        let tactic = compileWith { limits with Fuel = Int64.MaxValue } (program endless)
        use cancellation = new CancellationTokenSource()
        let running = TacticEngine.runAsync scripted tactic cancellation.Token
        let! other = runWith limits (program harmless) scripted
        Assert.Equal(TacticOutcome.Finished TacticStatus.Succeeded, other.Outcome)
        Assert.False running.IsCompleted
        cancellation.Cancel()
        let! run = running.WaitAsync timeLimit
        assertAborted TacticAbort.Cancelled run
    }

/// A macro that calls itself with `padding` backtracking points on either side of the call.
let private wideRecursion (padding: int) : TacticProgram =
    let filler = List.replicate padding (Tactic.OrElse(harmless, harmless))
    let body = Tactic.Sequence(filler @ [ call "wide" ] @ filler)
    { Entry = call "wide"; Macros = [ MacroName "wide", body ] }

/// The largest such method that the gate still admits, and so the largest stack frame.
let private widestRecursion: Lazy<TacticProgram> =
    lazy
        (Seq.initInfinite (fun index -> wideRecursion (index + 1))
         |> Seq.takeWhile (fun source -> (TacticEngine.compile limits source).IsOk)
         |> Seq.last)

[<Fact>]
let ``stack safety: the largest admitted method recurses to the depth limit without overflowing`` () =
    assertStopsQuickly TacticAbort.CallDepthExceeded limits widestRecursion.Value scripted

[<Fact>]
let ``stack safety: the stack probe stops recursion when the depth limit is set far too high`` () =
    let limits =
        { limits with
            MaxCallDepth = Int32.MaxValue
            Fuel = Int64.MaxValue
            ThreadStackBytes = 1_048_576 }

    assertStopsQuickly TacticAbort.CallDepthExceeded limits widestRecursion.Value scripted

[<Fact>]
let ``raw CIL loop without ConsumeFuel is blocked by the back-edge scan`` () =
    let image = Attacks.loopsWithoutFuel ()
    Assert.Contains("br", PeInspector.opcodes image)

    assertScanRejects image (function
        | GateViolation.UnfueledBackEdge("Run", _) -> true
        | _ -> false)

[<Theory>]
[<InlineData(0)>]
[<InlineData(-1)>]
let ``raw CIL loop that burns no fuel or refunds it is blocked by the back-edge scan`` (amount: int) =
    assertScanRejects (Attacks.loopsWithFuelAmount amount) (function
        | GateViolation.UnfueledBackEdge("Run", _) -> true
        | _ -> false)

[<Fact>]
let ``raw CIL loop that jumps past its fuel charge is blocked by the back-edge scan`` () =
    assertScanRejects (Attacks.loopsAroundFuel ()) (function
        | GateViolation.UnfueledBackEdge("Run", _) -> true
        | _ -> false)

[<Fact>]
let ``raw CIL loop that burns fuel is admitted`` () = assertAdmitted (Attacks.loopsWithFuelAmount 1)

[<Fact>]
let ``raw CIL recursion without a depth check is blocked by the call-guard scan`` () =
    assertScanRejects (Attacks.recursesWithoutGuard ()) (fun violation ->
        violation = GateViolation.UnguardedCall("Run", "no fuel and depth check on entry"))

[<Fact>]
let ``raw CIL recursion that undercounts its depth is blocked by the call-guard scan`` () =
    assertScanRejects (Attacks.undercountsDepth ()) (fun violation ->
        violation = GateViolation.UnguardedCall("Run", "stray LeaveCall"))
