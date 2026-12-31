/// The two real extractions behind the firewall: the corpus sweep, the defensive-copy TOCTOU race,
/// and the fault injection that 0x0602 exists for. LSEC-QA section 2 requires these against the
/// extracted kernel, not against stand-ins.
module Leana.KernelBridge.Tests.ExtractedKernelTests

open System
open System.Threading
open Leana.Corpus
open Leana.KernelBridge
open Leana.KernelBridge.Tests
open Leana.Wire
open Leana.Wire.Tests
open Xunit

/// Rounds of the TOCTOU race. Enough for the attacking writer to land inside many snapshots.
[<Literal>]
let private RaceRounds = 2_000

let private everythingBytes: byte[] = Container.toBytes HostScenarios.everything

/// The extracted F# kernel and the extracted C11 kernel, as a pair behind the firewall.
let realPair () : KernelPair * IDisposable =
    let native = KernelArtifacts.loadKernel ()

    { InProcess = ExtractedKernel() :> IKernel
      Native = native :> IKernel },
    native :> IDisposable

let private statusOf (verdict: KernelVerdict) : uint32 =
    verdict |> KernelVerdict.status |> KernelStatus.value

/// The two verdicts a certificate can give while one payload word is being toggled: the intact
/// one (0x0000) and the one every changed payload byte gives, because Stage 1 re-hashes the copy
/// (0x0108). A torn or a caught copy lands on the second; a copy taken before the change on the
/// first. No third verdict may appear.
let private allowedRaceVerdicts: uint32 list = [ 0x0000u; uint32 StatusCode.ERR_HDR_SHA256_MISMATCH ]

/// The firewall must not change what the real kernel says: every certificate fixture, in both input
/// forms, gives exactly its manifest code through both real kernels.
[<Fact>]
let ``the firewall passes the real kernels' codes through unchanged for the whole corpus`` () =
    let pair, disposable = realPair ()

    try
        for fixture in ConcurrencyTests.certificateFixtures do
            let bytes = Repository.committedBytes fixture

            let inputs =
                match Framing.split bytes with
                | Ok container -> [ FileBytes bytes; Slices(CertificateSlices.ofContainer container) ]
                | Error _ -> [ FileBytes bytes ]

            for input in inputs do
                Assert.Equal(
                    (fixture.Entry.Id, fixture.Entry.Expected),
                    (fixture.Entry.Id, statusOf (KernelFirewall.verifyBoth pair input)))
    finally
        disposable.Dispose()

/// The defensive-copy race of LSEC-QA section 2: an adversarial thread keeps flipping payload
/// words of the caller's arrays while both real kernels verify. Every verdict must be one of the
/// two deterministic outcomes of the bytes the snapshot caught, both extractions must agree on
/// every single call, and no host fault may appear.
let private survivesRace (startAttacker: CancellationTokenSource -> unit) (rounds: int) (pair: KernelPair) (input: unit -> CallerInput) : unit =
    use finished = new CancellationTokenSource()
    startAttacker finished

    try
        for _ in 1..rounds do
            let verdict = KernelFirewall.verifyBoth pair (input ())

            match verdict with
            | RejectedByHost fault -> Assert.Fail $"a host fault appeared: {fault}"
            | _ ->
                Assert.Contains(statusOf verdict, allowedRaceVerdicts)
    finally
        finished.Cancel()

/// The race on the slice form, with both real kernels behind the firewall.
[<Fact>]
let ``an adversarial writer on the caller's slices cannot corrupt a verdict`` () =
    let header, sections = ConcurrencyTests.ownSections ()
    let pair, disposable = realPair ()

    let attacker (finished: CancellationTokenSource) =
        let writer =
            Thread(fun () ->
                while not finished.IsCancellationRequested do
                    sections.Arena[1] <- sections.Arena[1] ^^^ 1u
                    sections.Sbpf[8] <- sections.Sbpf[8] ^^^ 1u)

        writer.Start()

    try
        survivesRace attacker RaceRounds pair (fun () -> ConcurrencyTests.slicesOf header sections)
    finally
        disposable.Dispose()

/// The same race on the file form: the caller's byte array is the moving target.
[<Fact>]
let ``an adversarial writer on the caller's file bytes cannot corrupt a verdict`` () =
    let bytes = Array.copy everythingBytes
    let pair, disposable = realPair ()

    let attacker (finished: CancellationTokenSource) =
        let writer =
            Thread(fun () ->
                while not finished.IsCancellationRequested do
                    for index in 0 .. 7 do
                        bytes[100 + index] <- bytes[100 + index] ^^^ 0xFFuy)

        writer.Start()

    try
        survivesRace attacker RaceRounds pair (fun () -> FileBytes bytes)
    finally
        disposable.Dispose()

/// Verifying the corpus from many threads gives the sequential verdicts, across both real
/// kernels, with no scratch buffer ever shared between concurrent calls.
[<Fact>]
let ``concurrent calls on the real kernels give the sequential verdicts`` () =
    let pair, disposable = realPair ()

    try
        ConcurrencyTests.assertParallelMatchesSequential pair
    finally
        disposable.Dispose()

/// An F# kernel that disagrees with the real C11 kernel is caught as 0x0602, exactly as the host
/// manifest's divergence rows require.
[<Fact>]
let ``a diverging F# extraction is caught with the host parity code`` () =
    use native = KernelArtifacts.loadKernel ()

    let diverging =
        { new IKernel with
            member _.RequiredScratchWords(nodeCount, auxPoolWords, lratWordCount, sbpfWordCount) =
                (native :> IKernel).RequiredScratchWords(nodeCount, auxPoolWords, lratWordCount, sbpfWordCount)

            member _.VerifyKcertBuffer(_, _, _, _) = 0x0204u }

    let verdict =
        KernelFirewall.verifyBoth (KernelDoubles.pair diverging native) (FileBytes everythingBytes)

    Assert.Equal(RejectedByHost(ParityDivergence(KernelStatus 0x0204u, KernelStatus 0u)), verdict)
