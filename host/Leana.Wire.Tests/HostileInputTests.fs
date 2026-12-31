module Leana.Wire.Tests.HostileInputTests

open Leana.Corpus
open Leana.Reference
open Leana.Wire
open Xunit

[<Literal>]
let private Mutations = 20_000

[<Literal>]
let private NoiseInputs = 5_000

[<Literal>]
let private MaxNoiseBytes = 512

/// Decoding must be total, must round-trip whatever it accepts, and must name the first wire fault.
[<Fact>]
let ``mutated certificates never make the decoder throw or disagree`` () =
    let random = SplitMix64 2UL

    for _ in 1..Mutations do
        CorpusTests.assertDecoderAgrees (Mutator.next random)

[<Fact>]
let ``random bytes never make the decoder throw`` () =
    let random = SplitMix64 3UL

    for _ in 1..NoiseInputs do
        let noise = Array.init (random.Below MaxNoiseBytes) (fun _ -> byte (random.Next()))
        Assert.True(Result.isError (CertificateCodec.decode noise))

/// Every prefix of a certificate that uses all four sections.
[<Fact>]
let ``no truncation is accepted`` () =
    let bytes = Draft.build (Draft.ofCertificate Baselines.everythingCertificate) []

    for length in 0 .. bytes.Length - 1 do
        CorpusTests.assertDecoderAgrees (Array.truncate length bytes)
        Assert.True(Result.isError (CertificateCodec.decode (Array.truncate length bytes)))

/// Shows that the mutator does its job: a campaign that stalled in Stage 1 would test very little.
[<Fact>]
let ``the mutator reaches every stage and both outcomes`` () =
    let random = SplitMix64 2UL

    let stages =
        Seq.init Mutations (fun _ -> ReferenceChecker.verify Sufficient (Mutator.next random) >>> 8)
        |> Set.ofSeq

    Assert.Equal<Set<uint32>>(set [ 0u; 1u; 2u; 4u ], stages)
