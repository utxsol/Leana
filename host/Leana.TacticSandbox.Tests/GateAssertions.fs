/// Checks on what the gate, and each of its layers, does with an image.
module Leana.TacticSandbox.Tests.GateAssertions

open System
open System.Collections.Immutable
open System.Reflection
open System.Runtime.Loader
open Leana.TacticContracts
open Leana.TacticSandbox
open Xunit

let limits = SandboxLimits.defaults

let scan (image: byte[]) : GateViolation list = MetadataScan.check limits (ImmutableArray.Create<byte> image)

let ilVerify (image: byte[]) : string list = IlVerifyLayer.check (ImmutableArray.Create<byte> image)

let private hasError (code: string) (errors: string list) : bool =
    errors |> List.exists (fun error -> error.StartsWith($"{code}:"))

let private isLoaded (image: byte[]) : bool =
    let id = PeInspector.moduleId image

    AppDomain.CurrentDomain.GetAssemblies()
    |> Array.exists (fun assembly -> assembly.ManifestModule.ModuleVersionId = id)

/// The whole gate refuses the image in its metadata scan, for the expected reason, and nothing was loaded.
let assertScanRejects (image: byte[]) (isExpected: GateViolation -> bool) : unit =
    match SandboxGate.admit limits image with
    | Error(GateRejection.MetadataScan violations) ->
        Assert.True(List.exists isExpected violations, $"rejected for another reason: %A{violations}")
    | Error(GateRejection.IlVerify errors) -> Assert.Fail $"only ILVerify rejected it: %A{errors}"
    | Ok _ -> Assert.Fail "the gate admitted the image"

    Assert.False(isLoaded image)

/// The metadata scan has nothing to object to, so ILVerify is the layer that refuses the image.
let assertOnlyIlVerifyRejects (image: byte[]) (errorCode: string) : unit =
    match SandboxGate.admit limits image with
    | Error(GateRejection.IlVerify errors) ->
        Assert.True(hasError errorCode errors, $"rejected for another reason: %A{errors}")
    | Error(GateRejection.MetadataScan violations) -> Assert.Fail $"the scan rejected it: %A{violations}"
    | Ok _ -> Assert.Fail "the gate admitted the image"

    Assert.False(isLoaded image)

/// ILVerify refuses the image even without the metadata scan in front of it.
let assertIlVerifyAlsoRejects (image: byte[]) (errorCode: string) : unit =
    let errors = ilVerify image
    Assert.True(hasError errorCode errors, $"ILVerify said: %A{errors}")

/// Records that ILVerify alone would let the image through: the scan is the only pre-JIT defence.
let assertIlVerifyAccepts (image: byte[]) : unit = Assert.Empty(ilVerify image)

let assertAdmitted (image: byte[]) : unit =
    match SandboxGate.admit limits image with
    | Ok _ -> ()
    | Error rejection -> Assert.Fail $"rejected: %A{rejection}"

/// Loads an image into a context and calls its `Run`, with no gate in the way.
let runUngated (context: AssemblyLoadContext) (image: byte[]) : TacticStatus =
    use stream = new IO.MemoryStream(image)
    let assembly = context.LoadFromStream stream
    let methods = assembly.GetTypes() |> Array.collect _.GetMethods()
    let entry = methods |> Array.find (fun m -> m.Name = "Run")
    let run = entry.CreateDelegate<Func<ITacticHost, ITacticMeter, TacticStatus>>()
    run.Invoke(ScriptedHost(), UnlimitedMeter())

/// Shows that the attack is real: without the gate, the runtime loads and runs the image.
let assertRunsWithoutGate (image: byte[]) : unit =
    let context = AssemblyLoadContext("ungated", isCollectible = true)
    Assert.Equal(TacticStatus.Succeeded, runUngated context image)
    context.Unload()
