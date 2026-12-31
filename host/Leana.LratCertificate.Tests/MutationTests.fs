module Leana.LratCertificate.Tests.MutationTests

open Leana.LratCertificate
open Leana.Solvers
open Leana.Solvers.Tests
open Leana.Wire
open Xunit

let private at (index: int) (value: uint32) (words: uint32[]) = Array.updateAt index value words
let private noEmpty = 0x0407u
let private badOp = 0x0403u
let private badId = 0x0404u
let private rupFailed = 0x0405u
let private ratFailed = 0x0406u
let private ratMarker = KcertLrat.RatMarker
let private template = Refutation.ofWords RatTests.ratRefutation |> Pipelines.orFail
let private wrongPivotMarkerIndex = 36
let private secondCandidateWordIndex = 20

let private finalIsUnit (appendDeletion: bool) : uint32[] =
    let square =
        [| 0u; 2u; 4u; 1u
           2u; 2u; 4u; 2u; 2u; 5u
           2u; 3u; 4u; 2u; 3u; 5u |]
    let unitStep = [| 1u; 5u; 1u; 2u; 2u; 1u; 2u |]

    if appendDeletion then
        Array.concat [ square; unitStep; [| 2u; 1u; 5u |] ] |> at 3 2u
    else
        Array.append square unitStep

let private malformedCertificates () : TheoryData<string, uint32, uint32[]> =
    let result = TheoryData<string, uint32, uint32[]>()

    [ "missing final clause", noEmpty, finalIsUnit false
      "missing final clause with later deletion", noEmpty, finalIsUnit true
      "inactive hint", badId, at 13 99u GuardTests.contradiction
      "self hint", badId, at 13 3u GuardTests.contradiction
      "clause ID equals initial count", badId, at 9 2u GuardTests.contradiction
      "missing RAT candidate", badId, at 13 (ratMarker ||| 99u) GuardTests.contradiction
      "deleted clause is missing", badId, at 3 2u GuardTests.contradiction |> fun words -> Array.append words [| 2u; 1u; 99u |]
      "variable above maximum", badOp, at 7 5u GuardTests.contradiction
      "unknown operation", badOp, at 8 77u GuardTests.contradiction
      "truncated addition", 0x0401u, GuardTests.contradiction[0..12]
      "wrong RUP antecedents", rupFailed, at 13 1u GuardTests.contradiction |> at 12 1u
      "RAT with an empty pivot", ratFailed, at 13 (ratMarker ||| 1u) GuardTests.contradiction
      "RAT candidate does not contain the pivot", ratFailed, RatTests.ratRefutation |> at wrongPivotMarkerIndex (ratMarker ||| 7u) |> at secondCandidateWordIndex 6u ]
    |> List.iter result.Add

    result

[<Theory; MemberData(nameof malformedCertificates)>]
let referenceAndBothKernelsAgreeOnStage4Faults (name: string) (expected: uint32) (words: uint32[]) : unit =
    match LratChecker.check words with
    | Error error -> Assert.Equal<uint32>(expected, error.Code)
    | Ok _ -> Assert.Fail $"reference accepted {name}"

    let actual = Pipelines.reframe template words
    Assert.Equal<uint32>(expected, actual)

[<Fact>]
let aPositionMismatchIsReportedByTheKernelButRecordedByTheStandaloneChecker () : unit =
    let words = at 0 1u GuardTests.contradiction
    let summary = Pipelines.reference words
    Assert.Equal(1u, summary.ObligationId)
    Assert.Equal(0x0402u, Pipelines.reframe template words)
    Assert.Equal(Error(BlockError.ObligationId(0u, 1u)), Refutation.ofWords words)
