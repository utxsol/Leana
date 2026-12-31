module Leana.LratCertificate.Tests.GuardTests

open Leana.LratCertificate
open Leana.Solvers
open Leana.Solvers.Tests
open Leana.Wire
open Xunit

let contradiction: uint32[] =
    [| 0u; 1u; 2u; 1u
       1u; 2u; 1u; 3u
       1u; 3u; 0u; 2u; 1u; 2u |]

type Case =
    { Name: string
      Words: uint32[]
      Expected: BlockError }

let private replace (index: int) (value: uint32) (words: uint32[]) =
    words |> Array.updateAt index value

let private malformedCases () : TheoryData<Case> =
    let result = TheoryData<Case>()

    [ { Name = "empty input"
        Words = [||]
        Expected = BlockError.Truncated(0, 1UL, 0) }
      { Name = "short header"
        Words = contradiction[0..2]
        Expected = BlockError.Truncated(3, 1UL, 0) }
      { Name = "obligation ID"
        Words = replace 0 1u contradiction
        Expected = BlockError.ObligationId(0u, 1u) }
      { Name = "zero variable"
        Words = replace 1 0u contradiction
        Expected = BlockError.MaxVariable(1, 0u) }
      { Name = "too many variables"
        Words = replace 1 (uint32 KcertLrat.MaxVariableId + 1u) contradiction
        Expected = BlockError.MaxVariable(1, uint32 KcertLrat.MaxVariableId + 1u) }
      { Name = "huge clause count"
        Words = replace 2 System.UInt32.MaxValue contradiction
        Expected = BlockError.Truncated(4, uint64 System.UInt32.MaxValue + 1UL, 10) }
      { Name = "huge literal count"
        Words = replace 4 System.UInt32.MaxValue contradiction
        Expected = BlockError.Truncated(5, uint64 System.UInt32.MaxValue, 9) }
      { Name = "zero literal"
        Words = replace 5 0u contradiction
        Expected = BlockError.Literal(5, 0u, 1u) }
      { Name = "literal above max"
        Words = replace 7 5u contradiction
        Expected = BlockError.Literal(7, 5u, 1u) }
      { Name = "huge combined addition length"
        Words = replace 11 System.UInt32.MaxValue (replace 10 System.UInt32.MaxValue contradiction)
        Expected = BlockError.Truncated(12, 2UL * uint64 System.UInt32.MaxValue, 2) }
      { Name = "unknown operation"
        Words = replace 8 77u contradiction
        Expected = BlockError.UnknownOperation(8, 77u) }
      { Name = "leftover words"
        Words = Array.append contradiction [| 7u |]
        Expected = BlockError.LeftoverWords 1 } ]
    |> List.iter result.Add

    result

[<Theory; MemberData(nameof malformedCases)>]
let malformedWordsReturnTypedErrors (case: Case) : unit =
    Assert.Equal(Error case.Expected, LratBlock.decode (Leana.Solvers.ObligationId 0u) case.Words)

[<Fact>]
let everyPrefixOfAValidBlockReturnsTruncation () : unit =
    for count in 0 .. contradiction.Length - 1 do
        match LratBlock.decode (Leana.Solvers.ObligationId 0u) contradiction[0 .. count - 1] with
        | Error(BlockError.Truncated _) -> ()
        | other -> Assert.Fail $"prefix {count}: %A{other}"

[<Fact>]
let aTypedBlockRoundTripsAndPreservesClauseIDs () : unit =
    let obligation = Pipelines.orFail (LratBlock.decode (Leana.Solvers.ObligationId 0u) contradiction)
    let certificate = Refutation.ofObligation obligation
    let roundTrip = CertificateCodec.encode certificate |> Pipelines.orFail |> CertificateCodec.decode |> Pipelines.orFail
    Assert.Equal(certificate, roundTrip)

    match obligation.Steps with
    | [| Add { ClauseId = ClauseId 3u; Literals = [||]; Hints = [| Rup(ClauseId 1u); Rup(ClauseId 2u) |] } |] -> ()
    | actual -> Assert.Fail $"%A{actual}"

[<Fact>]
let theEmptyClauseFormulaKeepsItsTypedLiteralArrayShape () : unit =
    let formula = Formulas.ofDimacs 0 [ [] ]
    let proof = [ LratStep.AddClause(2u, [], [ LratHint.Rup 1u ]) ]
    let words = LratObligation.create (Leana.Solvers.ObligationId 0u) formula proof |> Pipelines.orFail
    let obligation = Pipelines.orFail (LratBlock.decode (Leana.Solvers.ObligationId 0u) words)
    Assert.Equal(1u, obligation.MaxVarId)
    Assert.Equal<Literal[][]>([| [||] |], obligation.InitialClauses)
