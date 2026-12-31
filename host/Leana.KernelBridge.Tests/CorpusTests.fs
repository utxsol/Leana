/// Tests of the firewall and the corpus harness with stand-in kernels. None of this is a parity result:
/// parity needs the two extracted kernels.
module Leana.KernelBridge.Tests.CorpusTests

open Leana.Corpus
open Leana.KernelBridge
open Leana.KernelBridge.Tests
open Leana.KernelBridge.Tests.CorpusHarness
open Leana.Wire
open Leana.Wire.Tests
open Xunit

let private fixtures: Fixture list = Repository.fixtures

let private referencePair: KernelPair =
    KernelDoubles.pair KernelDoubles.reference KernelDoubles.reference

let private inputsOf (bytes: byte[]) : CallerInput list =
    match Framing.split bytes with
    | Ok container -> [ FileBytes bytes; Slices(CertificateSlices.ofContainer container) ]
    | Error _ -> [ FileBytes bytes ]

/// The firewall must not change what the kernel says, whether the caller passes a file or slices.
[<Fact>]
let ``the firewall passes the reference checker's code through unchanged for the whole corpus`` () =
    for fixture in fixtures |> List.filter _.Entry.Kind.IsCertificateFile do
        for input in inputsOf (Repository.committedBytes fixture) do
            let verdict = KernelFirewall.verifyBoth referencePair input
            Assert.Equal((fixture.Entry.Id, KernelStatus fixture.Entry.Expected), (fixture.Entry.Id, KernelVerdict.status verdict))

[<Fact>]
let ``the harness reproduces the manifest with the reference checker, short scratch included`` () =
    Assert.Empty(unexpected KernelDoubles.reference fixtures)

[<Fact>]
let ``the harness reports every fixture a wrong kernel gets wrong`` () =
    let wrong = fixtures |> List.filter (fun fixture -> fixture.Entry.Expected <> 0u)
    Assert.Equal(wrong.Length, (unexpected (KernelDoubles.returning 0u) fixtures).Length)

[<Fact>]
let ``the harness reports every divergence`` () =
    let kernels = KernelDoubles.pair KernelDoubles.reference (KernelDoubles.returning 0u)
    let rejected = fixtures |> List.filter (fun fixture -> fixture.Entry.Expected <> 0u)
    Assert.Equal(rejected.Length, (divergent kernels fixtures).Length)
    Assert.Empty(divergent referencePair fixtures)

[<Fact>]
let ``the scratch-fill check catches a kernel that reads stale scratch`` () =
    Assert.Equal(fixtures.Length, (fillDependent KernelDoubles.readsDirtyScratch fixtures).Length)

[<Fact>]
let ``the scratch-fill check passes for the stand-ins, in process and native`` () =
    use native = StubLibrary.load ()
    Assert.Empty(fillDependent KernelDoubles.reference fixtures)
    Assert.Empty(fillDependent native fixtures)
