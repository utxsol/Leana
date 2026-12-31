module Leana.KernelBridge.Tests.FirewallTests

open System
open Leana.Corpus
open Leana.KernelBridge
open Leana.KernelBridge.Tests
open Leana.Wire
open Leana.Wire.Tests
open Xunit

let private hostEntries: Entry list =
    Repository.entries |> List.filter _.Kind.IsHostScenario

let hostScenarios () : TheoryData<string> =
    hostEntries |> Seq.map _.Id |> TheoryData<string>

let private statusWord (verdict: KernelVerdict) : uint32 =
    verdict |> KernelVerdict.status |> KernelStatus.value

[<Fact>]
let ``the host rows of the manifest and the scenarios are the same set`` () =
    let rows = hostEntries |> List.map _.Id |> Set.ofList
    Assert.Equal<Set<string>>(rows, HostScenarios.all |> Map.keys |> Set.ofSeq)

[<Theory; MemberData(nameof hostScenarios)>]
let ``a host scenario gives the expected code`` (id: string) =
    let entry = hostEntries |> List.find (fun entry -> entry.Id = id)
    let scenario = HostScenarios.all[id]
    Assert.Equal(entry.Expected, statusWord (KernelFirewall.verifyBoth scenario.Kernels scenario.Input))

    let laterFault =
        scenario.LaterFault
        |> Option.map (fun (kernels, input) -> statusWord (KernelFirewall.verifyBoth kernels input))

    Assert.Equal(ValueOption.toOption entry.Masked, laterFault)

/// 0x0601 must not depend on which entry point the caller uses.
[<Fact>]
let ``single-kernel calls refuse bad arrays without calling the kernel`` () =
    let kernels = KernelDoubles.pair KernelDoubles.unreachable KernelDoubles.unreachable
    let input = Slices { HostScenarios.soundSlices with LratWords = HostScenarios.missing }
    let expected = RejectedByHost(NullOrMisaligned(MissingSlice LratSection))
    Assert.Equal(expected, KernelFirewall.verifyInProcess kernels input)
    Assert.Equal(expected, KernelFirewall.verifyNative kernels input)

[<Fact>]
let ``a divergence reports both status words`` () =
    let kernels =
        KernelDoubles.pair (KernelDoubles.returning 0u) (KernelDoubles.returning 0x0204u)

    Assert.Equal(
        RejectedByHost(ParityDivergence(KernelStatus 0u, KernelStatus 0x0204u)),
        KernelFirewall.verifyBoth kernels (Slices HostScenarios.soundSlices)
    )

[<Theory>]
[<InlineData(0x0999u)>]
[<InlineData(0x0602u)>]
[<InlineData(0xFFFFFFFFu)>]
let ``an agreed but unregistered status is passed on unchanged and is no success`` (word: uint32) =
    let kernel = KernelDoubles.returning word
    let verdict = KernelFirewall.verifyBoth (KernelDoubles.pair kernel kernel) (Slices HostScenarios.soundSlices)
    Assert.Equal(RejectedByKernel(KernelStatus word), verdict)
    Assert.Equal(word, statusWord verdict)

[<Fact>]
let ``a kernel that overwrites its input cannot affect the caller or the other kernel`` () =
    let bytes = Container.toBytes HostScenarios.everything
    let original = Array.copy bytes
    let kernels = KernelDoubles.pair KernelDoubles.writesToInput KernelDoubles.reference

    Assert.Equal(
        RejectedByHost(ParityDivergence(KernelStatus 0x0102u, KernelStatus 0u)),
        KernelFirewall.verifyBoth kernels (FileBytes bytes)
    )

    Assert.Equal<byte>(original, bytes)

/// Records the arguments of the last call.
type private Recorder() =
    let mutable counts = 0u, 0u, 0u, 0u
    let mutable lengths = 0, 0un, 0, 0un
    member _.Counts = counts
    member _.Lengths = lengths

    interface IKernel with
        member _.RequiredScratchWords(nodeCount, auxPoolWords, lratWordCount, sbpfWordCount) =
            counts <- nodeCount, auxPoolWords, lratWordCount, sbpfWordCount
            77u

        member _.VerifyKcertBuffer(input, inputLength, scratch, scratchLength) =
            lengths <- input.Length, inputLength, scratch.Length, scratchLength
            0u

let private record (bytes: byte[]) : Recorder =
    let recorder = Recorder()

    KernelFirewall.verifyInProcess (KernelDoubles.pair recorder KernelDoubles.unreachable) (FileBytes bytes)
    |> ignore

    recorder

[<Fact>]
let ``scratch has exactly the size the kernel computes from the raw header counts`` () =
    let bytes = Array.zeroCreate<byte> Layout.HeaderBytes

    for index in 0..3 do
        BitConverter.TryWriteBytes(bytes.AsSpan(16 + 4 * index), 0xFFFFFFF0u + uint32 index) |> ignore

    let recorder = record bytes
    Assert.Equal((0xFFFFFFF0u, 0xFFFFFFF1u, 0xFFFFFFF2u, 0xFFFFFFF3u), recorder.Counts)
    Assert.Equal((64, 64un, 77, 77un), recorder.Lengths)

[<Fact>]
let ``an input without a whole header asks for scratch with zero counts`` () =
    let recorder = record (Array.create (Layout.HeaderBytes - 1) 0xFFuy)
    Assert.Equal((0u, 0u, 0u, 0u), recorder.Counts)
    Assert.Equal((63, 63un, 77, 77un), recorder.Lengths)

/// Only the first part of an oversized file is copied. The status is the one the whole file gives.
[<Fact>]
let ``a file above the largest possible size is rejected with the same code as in full`` () =
    let oversized = Array.zeroCreate<byte> (Layout.MaxCertificateBytes + 1_000)
    (Draft.build Baselines.minimal []).CopyTo(oversized, 0)
    let length, _, _, _ = (record oversized).Lengths
    Assert.InRange(length, Layout.MaxCertificateBytes + 1, oversized.Length - 1)
    let kernels = KernelDoubles.pair KernelDoubles.reference KernelDoubles.reference
    let expected = Leana.Reference.ReferenceChecker.verify Leana.Reference.Sufficient oversized
    Assert.Equal(expected, statusWord (KernelFirewall.verifyBoth kernels (FileBytes oversized)))

/// A kernel that asks for more than the contract allows is broken; there is no verdict to give.
[<Fact>]
let ``a scratch request above the contract limit stops the call`` () =
    let greedy =
        { new IKernel with
            member _.RequiredScratchWords(_, _, _, _) = KernelContract.MaxScratchWords + 1u
            member _.VerifyKcertBuffer(_, _, _, _) = 0u }

    let call () =
        KernelFirewall.verifyInProcess (KernelDoubles.pair greedy greedy) (Slices HostScenarios.soundSlices)
        |> ignore

    Assert.Throws<InvalidOperationException> call |> ignore
