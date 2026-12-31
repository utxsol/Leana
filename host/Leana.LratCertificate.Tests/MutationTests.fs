module Leana.LratCertificate.Tests.MutationTests

open Leana.LratCertificate
open Leana.Solvers.Tests
open Leana.Wire
open Xunit

let private at (index: int) (value: uint32) (words: uint32[]) = Array.updateAt index value words
let private contradiction = GuardTests.contradiction
let private truncated = 0x0401u
let private badOp = 0x0403u
let private badId = 0x0404u
let private rupFailed = 0x0405u
let private ratFailed = 0x0406u
let private noEmpty = 0x0407u
let private ratMarker = Leana.Solvers.KcertLrat.RatMarker
let private template = Refutation.ofWords RatTests.ratRefutation |> Pipelines.orFail
/// The first literal of the RAT step, and of the sixth initial clause, in `ratRefutation`.
let private ratStepLiteral = 27
let private sixthClauseLiteral = 20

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

let private cases (rows: (string * uint32 * uint32[]) list) : TheoryData<string, uint32, uint32[]> =
    let result = TheoryData<string, uint32, uint32[]>()
    rows |> List.iter result.Add
    result

let private structuralFaults () : TheoryData<string, uint32, uint32[]> =
    cases
        [ "short header", truncated, contradiction[0..2]
          "zero max_var_id", badOp, at 1 0u contradiction
          "max_var_id above the ceiling", badOp, at 1 (Layout.MaxLratVarId + 1u) contradiction
          "huge initial clause count", badOp, at 2 System.UInt32.MaxValue contradiction
          "huge step count", truncated, at 3 System.UInt32.MaxValue contradiction
          "huge literal count", truncated, at 4 System.UInt32.MaxValue contradiction
          "huge combined addition length", truncated,
          contradiction |> at 10 System.UInt32.MaxValue |> at 11 System.UInt32.MaxValue
          "literal word 0", badOp, at 5 0u contradiction
          "literal word 1", badOp, at 5 1u contradiction
          "variable above maximum", badOp, at 7 5u contradiction
          "literal word 0 in an addition", badOp, at ratStepLiteral 0u RatTests.ratRefutation
          "literal word 1 in an addition", badOp, at ratStepLiteral 1u RatTests.ratRefutation
          "unknown operation", badOp, at 8 77u contradiction
          "truncated addition", truncated, contradiction[0..12]
          "truncated deletion", truncated, Array.append (at 3 2u contradiction) [| 2u; 5u; 1u |] ]

let private derivationFaults () : TheoryData<string, uint32, uint32[]> =
    cases
        [ "missing final clause", noEmpty, finalIsUnit false
          "missing final clause with later deletion", noEmpty, finalIsUnit true
          "inactive hint", badId, at 13 99u contradiction
          "self hint", badId, at 13 3u contradiction
          "clause ID equals initial count", badId, at 9 2u contradiction
          "clause ID of 2^31", badId, at 9 0x80000000u contradiction
          "RAT hint names an inactive clause", badId, at 13 (ratMarker ||| 99u) contradiction
          "deleted clause is missing", badId, Array.append (at 3 2u contradiction) [| 2u; 1u; 99u |]
          "addition without hints", rupFailed, Array.append contradiction[0..10] [| 0u; 0u |]
          "wrong RUP antecedents", rupFailed, contradiction |> at 13 1u |> at 12 1u
          "RAT with an empty pivot", ratFailed, at 13 (ratMarker ||| 1u) contradiction
          "RAT candidate does not contain the pivot", ratFailed, at sixthClauseLiteral 6u RatTests.ratRefutation
          "RAT step omits an active candidate", ratFailed, RatTests.omittedCandidateRefutation ]

let private assertReferenceAndKernels (name: string) (expected: uint32) (words: uint32[]) : unit =
    match LratChecker.check words with
    | Error error -> Assert.Equal<uint32>(expected, error.Code)
    | Ok _ -> Assert.Fail $"reference accepted {name}"

    Assert.Equal<uint32>(expected, Pipelines.reframe template words)

[<Theory; MemberData(nameof structuralFaults)>]
let theAdapterReferenceAndKernelsAgreeOnStructuralFaults (name: string) (expected: uint32) (words: uint32[]) : unit =
    assertReferenceAndKernels name expected words

    match Refutation.ofWords words with
    | Error(BlockError.Malformed error) -> Assert.Equal<uint32>(expected, uint32 error.Status)
    | other -> Assert.Fail $"adapter gave %A{other} for {name}"

[<Theory; MemberData(nameof derivationFaults)>]
let theReferenceAndKernelsAgreeOnDerivationFaults (name: string) (expected: uint32) (words: uint32[]) : unit =
    assertReferenceAndKernels name expected words

[<Fact>]
let theLargestDeclaredVariableCountIsAccepted () : unit =
    Assert.Equal(0u, Pipelines.verifyWords (at 1 Layout.MaxLratVarId contradiction))

[<Fact>]
let aPositionMismatchIsReportedByTheKernelButRecordedByTheStandaloneChecker () : unit =
    let words = at 0 1u contradiction
    let summary = Pipelines.reference words
    Assert.Equal(1u, summary.ObligationId)
    Assert.Equal(0x0402u, Pipelines.reframe template words)

    match Refutation.ofWords words with
    | Error(BlockError.Malformed error) -> Assert.Equal(StatusCode.ERR_LRAT_BAD_OBLIGATION_ID, error.Status)
    | other -> Assert.Fail $"%A{other}"
