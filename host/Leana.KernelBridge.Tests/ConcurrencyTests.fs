module Leana.KernelBridge.Tests.ConcurrencyTests

open System
open System.Threading
open System.Threading.Tasks
open Leana.Corpus
open Leana.KernelBridge
open Leana.KernelBridge.Tests
open Leana.Wire
open Leana.Wire.Tests
open Xunit

[<Literal>]
let RaceRounds = 2_000

[<Literal>]
let private ParallelRepeats = 8

[<Literal>]
let private Workers = 4

let timeout = TimeSpan.FromSeconds 30.

/// Arrays the test owns, so that it can keep writing to them after the call has started.
let ownSections () : uint32[] * Sections =
    let sections = HostScenarios.everything.Sections

    Array.copy HostScenarios.everything.HeaderWords,
    { Arena = Array.copy sections.Arena
      AuxPool = Array.copy sections.AuxPool
      Lrat = Array.copy sections.Lrat
      Sbpf = Array.copy sections.Sbpf }

let corrupt (header: uint32[]) (sections: Sections) : unit =
    for words in [ header; sections.Arena; sections.AuxPool; sections.Lrat; sections.Sbpf ] do
        Array.Fill(words, 0xFFFFFFFFu)

let slicesOf (header: uint32[]) (sections: Sections) : CallerInput =
    { HeaderWords = header
      Sections = sections }
    |> CertificateSlices.ofContainer
    |> Slices

/// Lets another thread change something exactly while the kernel is running.
let duringCall (change: unit -> unit) (verify: (unit -> unit) -> 'result) : 'result =
    use started = new ManualResetEventSlim(false)
    use changed = new ManualResetEventSlim(false)

    let attacker =
        Thread(fun () ->
            if started.Wait timeout then
                change ()
                changed.Set())

    attacker.Start()

    let result =
        verify (fun () ->
            started.Set()
            Assert.True(changed.Wait timeout, "the other thread never ran"))

    attacker.Join()
    result

/// The TOCTOU attack: every caller array is overwritten while the kernel is reading.
[<Fact>]
let ``overwriting the caller's slices during verification does not change the verdict`` () =
    let header, sections = ownSections ()

    let verdict =
        duringCall (fun () -> corrupt header sections) (fun pause ->
            let kernel = KernelDoubles.interruptedBy pause
            KernelFirewall.verifyInProcess (KernelDoubles.pair kernel KernelDoubles.unreachable) (slicesOf header sections))

    Assert.Equal(0xFFFFFFFFu, sections.Arena[0])
    Assert.Equal(PassedStages1To4, verdict)

[<Fact>]
let ``overwriting the caller's file bytes during verification does not change the verdict`` () =
    let bytes = Container.toBytes HostScenarios.everything

    let verdict =
        duringCall (fun () -> Array.Fill(bytes, 0xFFuy)) (fun pause ->
            let kernel = KernelDoubles.interruptedBy pause
            KernelFirewall.verifyInProcess (KernelDoubles.pair kernel KernelDoubles.unreachable) (FileBytes bytes))

    Assert.Equal(0xFFuy, bytes[0])
    Assert.Equal(PassedStages1To4, verdict)

/// Shows that the two tests above can fail: without the firewall the same attack is visible.
[<Fact>]
let ``the attack succeeds against a kernel called without the firewall`` () =
    let bytes = Container.toBytes HostScenarios.everything

    let status =
        duringCall (fun () -> Array.Fill(bytes, 0xFFuy)) (fun pause ->
            Invocation.run (KernelDoubles.interruptedBy pause) bytes)

    Assert.Equal(KernelStatus KernelDoubles.ContractBroken, status)

/// A writer that never stops may corrupt the copy, but both kernels must still see the same bytes.
[<Fact>]
let ``a caller that never stops writing cannot make the kernels diverge`` () =
    let header, sections = ownSections ()
    let kernel = KernelDoubles.interruptedBy (fun () -> Thread.Yield() |> ignore)
    use finished = new CancellationTokenSource()

    let writer =
        Thread(fun () ->
            while not finished.IsCancellationRequested do
                sections.Arena[1] <- sections.Arena[1] ^^^ 1u
                sections.Sbpf[8] <- sections.Sbpf[8] ^^^ 1u)

    writer.Start()

    try
        for _ in 1..RaceRounds do
            match KernelFirewall.verifyBoth (KernelDoubles.pair kernel kernel) (slicesOf header sections) with
            | PassedStages1To4 -> ()
            | RejectedByKernel status -> Assert.NotEqual(KernelDoubles.ContractBroken, KernelStatus.value status)
            | RejectedByHost fault -> Assert.Fail $"{fault}"
    finally
        finished.Cancel()
        writer.Join()

let certificateFixtures: Fixture[] =
    Repository.fixtures |> List.filter _.Entry.Kind.IsCertificateFile |> Array.ofList

/// Verifies the corpus several times over from many threads and compares with sequential calls.
let assertParallelMatchesSequential (kernels: KernelPair) : unit =
    let verify (fixture: Fixture) =
        KernelFirewall.verifyBoth kernels (FileBytes fixture.Bytes)

    let expected = Array.map verify certificateFixtures
    let work = Array.replicate ParallelRepeats certificateFixtures |> Array.concat
    let actual = Array.zeroCreate<KernelVerdict> work.Length
    let options = ParallelOptions(MaxDegreeOfParallelism = Workers)
    Parallel.For(0, work.Length, options, (fun index -> actual[index] <- verify work[index])) |> ignore
    Assert.Equal<KernelVerdict>(Array.replicate ParallelRepeats expected |> Array.concat, actual)

    Assert.DoesNotContain(RejectedByKernel(KernelStatus KernelDoubles.ContractBroken), expected)

[<Fact>]
let ``concurrent calls give the sequential verdicts and never share scratch`` () =
    KernelDoubles.pair
        (KernelDoubles.guardingScratch (fun () -> Thread.Yield() |> ignore) ignore)
        (KernelDoubles.guardingScratch (fun () -> Thread.Yield() |> ignore) ignore)
    |> assertParallelMatchesSequential

/// Shows that the scratch guard can fail: two calls are made to share one buffer on purpose. The
/// holder reaches its barrier only once it has claimed the buffer, and the probe waits on the far
/// side of that barrier, so the second call always finds the buffer taken — on any runner,
/// however much or little the thread pool overlaps work. If the guard stops detecting sharing,
/// the holder reports success instead and this control fails.
[<Fact>]
let ``the scratch guard detects a shared buffer`` () =
    let bytes = Container.toBytes HostScenarios.everything
    let shared = Array.zeroCreate<uint32> 1_000_000
    use holderIn = new ManualResetEventSlim(false)
    use probeDone = new ManualResetEventSlim(false)
    let probeStatus = ref None

    let kernel =
        KernelDoubles.guardingScratch
            (fun () ->
                holderIn.Set()

                if not (probeDone.Wait timeout) then
                    failwith "the probe call never ran inside the holder's window")
            ignore

    let runKernel () = Invocation.runWithScratch kernel bytes shared

    let probe =
        Thread(fun () ->
            if holderIn.Wait timeout then
                probeStatus := Some(runKernel ())
                probeDone.Set())

    probe.Start()
    let holderStatus = runKernel ()
    probe.Join()

    Assert.Equal(KernelStatus KernelDoubles.ContractBroken, holderStatus)
    Assert.Equal(Some(KernelStatus KernelDoubles.ContractBroken), !probeStatus)
