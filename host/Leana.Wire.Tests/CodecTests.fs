module Leana.Wire.Tests.CodecTests

open System
open Leana.Corpus
open Leana.Wire
open Xunit

[<Literal>]
let private RoundTrips = 5_000

let private assertEncodeError (expected: EncodeError) (certificate: Certificate) : unit =
    match CertificateCodec.encode certificate with
    | Ok _ -> Assert.Fail "expected an encode error"
    | Error actual -> Assert.Equal(expected, actual)

let private assertRejectedAs (expected: StatusCode) (certificate: Certificate) : unit =
    match CertificateCodec.encode certificate with
    | Error(NotCanonical error) -> Assert.Equal(expected, error.Status)
    | outcome -> Assert.Fail $"expected NotCanonical, got %A{outcome}"

/// Written out by hand from `.kcert.md` sections 2 and 3. The digest is `sha256sum` of the last 16
/// bytes, and the node's hash32 was computed separately with 64-bit shell arithmetic.
[<Fact>]
let ``the minimal certificate has the documented bytes`` () =
    let expected =
        Convert.FromHexString(
            String.concat
                ""
                [ "4C4E4143" // magic "LNAC"
                  "01000000" // major 1, minor 0
                  "00000000" // feature_flags
                  "00000000" // root_theorem_id
                  "01000000" // node_count
                  "000000000000000000000000" // aux, lrat and sbpf word counts
                  "105C3CD2660C9FFCCF06F614895BAA113A992943C8723F66DA54F51183FE82A8" // payload_sha256
                  "010000000000000000000000" // Universe 0
                  "84F2AF0E" ] // hash32
        )

    Assert.Equal(Ok expected, CertificateCodec.encode Baselines.minimalCertificate)

[<Fact>]
let ``random certificates survive encoding and decoding`` () =
    let random = SplitMix64 1UL

    for _ in 1..RoundTrips do
        let certificate = CertificateGenerator.certificate random

        match CertificateCodec.encode certificate with
        | Ok bytes -> Assert.Equal(Ok certificate, CertificateCodec.decode bytes)
        | Error error -> Assert.Fail $"{error} for %A{certificate}"

[<Fact>]
let ``a variable id that does not fit in a literal word is an encode error`` () =
    let obligation =
        { Baselines.contradictionObligation with
            InitialClauses = [| [| Positive(VarId 0x80000001u) |] |] }

    assertEncodeError
        FieldOverflow
        { Baselines.minimalCertificate with
            Obligations = [| obligation |] }

[<Fact>]
let ``a RAT marker for a clause id of 2^31 is an encode error`` () =
    let step =
        Add
            { ClauseId = ClauseId 3u
              Literals = [||]
              Hints = [| RatMarker(ClauseId 0x80000001u) |] }

    assertEncodeError
        FieldOverflow
        { Baselines.minimalCertificate with
            Obligations = [| { Baselines.contradictionObligation with Steps = [| step |] } |] }

[<Fact>]
let ``a section above its ceiling is an encode error`` () =
    let nodes =
        Array.create (Layout.MaxNodeCount + 1) Baselines.minimalCertificate.Nodes[0]

    assertEncodeError
        (SectionTooLarge ArenaSection)
        { Baselines.minimalCertificate with
            Nodes = nodes }

[<Fact>]
let ``the encoder refuses certificates that break a wire rule`` () =
    let minimal = Baselines.minimalCertificate
    let program = Baselines.programCertificate

    assertRejectedAs StatusCode.ERR_ARENA_EMPTY_OR_BAD_ROOT { minimal with Nodes = [||] }
    assertRejectedAs StatusCode.ERR_ARENA_EMPTY_OR_BAD_ROOT { minimal with RootTheorem = TermId 1u }
    assertRejectedAs StatusCode.ERR_HDR_FLAG_SECTION_CONFLICT { program with QttMode = Standard }
    assertRejectedAs StatusCode.ERR_AUX_MALFORMED_RECORD { minimal with AuxPool = [| RodataData [| 0u |] |] }
    assertRejectedAs StatusCode.ERR_AUX_MALFORMED_RECORD { program with AuxPool = [| RodataData [||] |] }

    assertRejectedAs
        StatusCode.ERR_AUX_MALFORMED_RECORD
        { Baselines.x64Certificate with
            X64Metadata = Absent }

    assertRejectedAs
        StatusCode.ERR_ARENA_RESERVED_NODE_BITS
        { minimal with
            Nodes = [| { minimal.Nodes[0] with Multiplicity = Linear } |] }

    assertRejectedAs
        StatusCode.ERR_SBPF_BAD_SUBHEADER
        { program with
            Sbpf = program.Sbpf |> ValueOption.map (fun block -> { block with Instructions = [||] }) }

/// The longest record there is. One word more cannot be described by the 16-bit length field.
[<Fact>]
let ``a rodata record holds at most 65535 words`` () =
    let withRodata count =
        { Baselines.programCertificate with
            Nodes = Baselines.minimalCertificate.Nodes
            RootTheorem = TermId 0u
            AuxPool = [| RodataData(Array.zeroCreate count) |] }

    Assert.True(Result.isOk (CertificateCodec.encode (withRodata 65_535)))
    assertRejectedAs StatusCode.ERR_AUX_MALFORMED_RECORD (withRodata 65_536)
