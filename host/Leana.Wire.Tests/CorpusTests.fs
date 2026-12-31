module Leana.Wire.Tests.CorpusTests

open Leana.Corpus
open Leana.Reference
open Leana.Wire
open Xunit

let private ids (select: Fixture -> bool) : TheoryData<string> =
    Repository.fixtures |> Seq.filter select |> Seq.map _.Entry.Id |> TheoryData<string>

let everyFixture () : TheoryData<string> = ids (fun _ -> true)

let singleFaults () : TheoryData<string> = ids (fun fixture -> fixture.Recipe.IsSingleFault)

let precedenceCases () : TheoryData<string> = ids (fun fixture -> fixture.Recipe.IsPrecedence)

let shortScratchFiles () : TheoryData<string> = ids (fun fixture -> fixture.Entry.Kind.IsShortScratchFile)

let private find (id: string) : Fixture =
    Repository.fixtures |> List.find (fun fixture -> fixture.Entry.Id = id)

let private hex (code: uint32) : string = $"0x%04X{code}"

let private supply (kind: EntryKind) : ScratchSupply =
    match kind with
    | ShortScratchFile -> OneWordShort
    | CertificateFile
    | HostScenario -> Sufficient

let private reference (bytes: byte[]) : string = hex (ReferenceChecker.verify Sufficient bytes)

/// This compares the corpus with the reference checker. It says nothing about any kernel.
[<Theory; MemberData(nameof everyFixture)>]
let ``the reference checker gives the expected code`` (id: string) =
    let fixture = find id
    let actual = ReferenceChecker.verify (supply fixture.Entry.Kind) (Repository.committedBytes fixture)
    Assert.Equal(hex fixture.Entry.Expected, hex actual)

[<Fact>]
let ``the committed files are what the generator builds`` () =
    let stale =
        Repository.fixtures
        |> List.filter (fun fixture -> Repository.committedBytes fixture <> fixture.Bytes)
        |> List.map _.Entry.Id

    Assert.Empty stale

[<Theory; MemberData(nameof singleFaults)>]
let ``the certificate is accepted before its single fault is applied`` (id: string) =
    match (find id).Recipe with
    | SingleFault(baseline, _) -> Assert.Equal(hex 0u, reference (Draft.build baseline []))
    | Valid _
    | Precedence _ -> Assert.Fail "not a single-fault fixture"

[<Theory; MemberData(nameof precedenceCases)>]
let ``each fault of a precedence case is real on its own`` (id: string) =
    let fixture = find id

    match fixture.Recipe, fixture.Entry.Masked with
    | Precedence(baseline, earlier, later), ValueSome masked ->
        Assert.Equal(hex 0u, reference (Draft.build baseline []))
        Assert.Equal(hex fixture.Entry.Expected, reference (Draft.build baseline [ earlier ]))
        Assert.Equal(hex masked, reference (Draft.build baseline [ later ]))
    | _ -> Assert.Fail "a precedence fixture needs two edits and a masked code"

[<Theory; MemberData(nameof shortScratchFiles)>]
let ``a short-scratch file gives its masked code when scratch is sufficient`` (id: string) =
    let fixture = find id
    Assert.Equal(ValueSome(reference fixture.Bytes), fixture.Entry.Masked |> ValueOption.map hex)

/// Codes that the strict decoder can find without the checks that only the kernel makes.
let private wireCodes: Set<uint32> =
    set [ 0x0101u..0x0108u ] + set [ 0x0201u; 0x0202u; 0x0203u; 0x0205u; 0x0206u; 0x0401u; 0x0403u ]

/// The decoder walks the file in kernel order, so where it can see the first fault it must name it.
let assertDecoderAgrees (bytes: byte[]) : unit =
    let expected = ReferenceChecker.verify Sufficient bytes

    match CertificateCodec.decode bytes with
    | Ok certificate ->
        Assert.DoesNotContain(expected, wireCodes)

        match CertificateCodec.encode certificate with
        | Ok encoded -> Assert.Equal<byte>(bytes, encoded)
        | Error error -> Assert.Fail $"decoded certificate does not encode: {error}"
    | Error error when wireCodes.Contains expected -> Assert.Equal(hex expected, hex (uint32 error.Status))
    | Error error when expected = 0u -> Assert.Equal(StatusCode.ERR_SBPF_BAD_SUBHEADER, error.Status)
    | Error _ -> ()

[<Theory; MemberData(nameof everyFixture)>]
let ``the strict decoder agrees with the reference checker on wire faults`` (id: string) =
    assertDecoderAgrees (find id).Bytes
