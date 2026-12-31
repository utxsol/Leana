/// `WeakReference` proof that every run unloads its load context, however it ends.
module Leana.TacticSandbox.Tests.LoadContextTests

open System
open System.Threading
open Leana.TacticContracts
open Leana.TacticSandbox
open Leana.TacticSandbox.Tests.Programs
open Xunit

/// Unloading is cooperative, so it can take a few collections. A retained context survives any number.
[<Literal>]
let private MaxCollections = 20

let private assertUnloaded (reference: WeakReference) : unit =
    let mutable collections = 0

    while reference.IsAlive && collections < MaxCollections do
        GC.Collect()
        GC.WaitForPendingFinalizers()
        collections <- collections + 1

    Assert.False(reference.IsAlive, "the load context is still alive")

let private cycles = 25

let private assertUnloadsAfter (expected: TacticOutcome) (limits: SandboxLimits) (entry: Tactic) createHost =
    task {
        let references = ResizeArray<WeakReference>()

        for _ in 1..cycles do
            let! run = runWith limits (program entry) createHost
            Assert.Equal(expected, run.Outcome)
            references.Add run.LoadContext

        Seq.iter assertUnloaded references
    }

[<Fact>]
let ``the load context unloads after a tactic succeeds`` () =
    assertUnloadsAfter (TacticOutcome.Finished TacticStatus.Succeeded) limits harmless scripted

[<Fact>]
let ``the load context unloads after a tactic fails`` () =
    let failure = TacticStatus.Failed(TacticFailure.Raised "no")
    assertUnloadsAfter (TacticOutcome.Finished failure) limits (Tactic.FailWith "no") scripted

[<Fact>]
let ``the load context unloads after a tactic runs out of fuel`` () =
    let limits = { limits with Fuel = 1_000L }
    assertUnloadsAfter (TacticOutcome.Aborted TacticAbort.FuelExhausted) limits endless scripted

[<Fact>]
let ``the load context unloads after the host throws`` () =
    let createHost (_: ITacticMeter) : ITacticHost = ScriptedHost(fun _ -> failwith "bug")
    let outcome = TacticOutcome.Faulted("Exception", "bug")
    assertUnloadsAfter outcome limits (Tactic.Step Step.Refl) createHost

[<Fact>]
let ``the load context unloads after a tactic is cancelled in mid-flight`` () =
    task {
        let tactic = compileWith { limits with Fuel = Int64.MaxValue } (program endless)

        for _ in 1..cycles do
            use cancellation = new CancellationTokenSource()
            use started = new SemaphoreSlim 0

            let createHost (_: ITacticMeter) : ITacticHost =
                started.Release() |> ignore
                ScriptedHost()

            let running = TacticEngine.runAsync createHost tactic cancellation.Token
            do! started.WaitAsync()
            cancellation.Cancel()
            let! run = running.WaitAsync stopLimit
            assertAborted TacticAbort.Cancelled run
            assertUnloaded run.LoadContext
    }

[<Fact>]
let ``a context that something still uses is reported as alive`` () =
    let context = TacticLoadContext()
    let reference = WeakReference context
    context.Unload()

    for _ in 1..MaxCollections do
        GC.Collect()
        GC.WaitForPendingFinalizers()

    Assert.True reference.IsAlive
    GC.KeepAlive context
