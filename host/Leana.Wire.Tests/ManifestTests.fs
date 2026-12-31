module Leana.Wire.Tests.ManifestTests

open System
open Leana.Corpus
open Leana.Wire
open Xunit

[<Fact>]
let ``every manifest quote appears in the spec file it names`` () =
    let missing =
        Repository.entries
        |> List.filter (fun entry ->
            match entry.Source with
            | SpecDocument fileName -> not ((Repository.readSpec fileName).Contains entry.Quote)
            | Ruling _ -> false)
        |> List.map _.Id

    Assert.Empty missing

[<Fact>]
let ``every Stage 1 to 4 and host code has a single-fault entry`` () =
    let isStage5Or6 (code: uint32) =
        code >>> 8 = 3u
        || code >>> 8 = 5u
        || code = uint32 StatusCode.ERR_LRAT_GOAL_CNF_MISMATCH

    let required =
        Enum.GetValues<StatusCode>() |> Seq.map uint32 |> Seq.filter (isStage5Or6 >> not) |> Set.ofSeq

    let covered =
        Repository.entries
        |> List.filter (fun entry -> entry.Masked.IsNone)
        |> List.map _.Expected
        |> Set.ofList

    Assert.Equal<Set<uint32>>(required, covered)

[<Fact>]
let ``a malformed manifest row is an error, not an exception`` () =
    let header = "id\tkind\texpected\tmasked\tlater_stage\tsource\tquote\n"

    let rows =
        [ "a\tkcert\t0x0101\t-\t-\t.kcert.md"
          "a\tfile\t0x0101\t-\t-\t.kcert.md\tq"
          "a\tkcert\t0101\t-\t-\t.kcert.md\tq"
          "a\tkcert\t0x0101\tnone\t-\t.kcert.md\tq" ]

    for row in rows do
        Assert.True(Result.isError (Manifest.parse (header + row)), row)

[<Fact>]
let ``exactly the faults that Stages 1 to 4 accept name a later-stage code`` () =
    for fixture in Repository.fixtures do
        let isAcceptedFault =
            fixture.Recipe.IsSingleFault && fixture.Entry.Kind.IsCertificateFile && fixture.Entry.Expected = 0u

        Assert.True((isAcceptedFault = fixture.Entry.LaterStage.IsSome), fixture.Entry.Id)
