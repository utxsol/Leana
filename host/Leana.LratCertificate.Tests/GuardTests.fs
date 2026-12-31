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

let private obligationOf (words: uint32[]) : Obligation =
    Refutation.ofWords words |> Pipelines.orFail |> _.Obligations |> Array.exactlyOne

[<Fact>]
let everyPrefixOfAValidBlockIsReportedAsTruncated () : unit =
    for count in 1 .. contradiction.Length - 1 do
        match Refutation.ofWords contradiction[0 .. count - 1] with
        | Error(BlockError.Malformed error) -> Assert.Equal(StatusCode.ERR_LRAT_TRUNCATED_STREAM, error.Status)
        | other -> Assert.Fail $"prefix {count}: %A{other}"

[<Fact>]
let aSectionMustHoldExactlyOneObligation () : unit =
    let second = Array.updateAt 0 1u contradiction
    Assert.Equal(Error(BlockError.ObligationCount 0), Refutation.ofWords [||])
    Assert.Equal(Error(BlockError.ObligationCount 2), Refutation.ofWords (Array.append contradiction second))

[<Fact>]
let aSectionAboveTheCeilingIsRefusedBeforeDecoding () : unit =
    let words = Array.zeroCreate<uint32> (Layout.MaxLratWords + 1)
    Assert.Equal(Error(BlockError.SectionTooLarge words.Length), Refutation.ofWords words)

[<Fact>]
let theCertificateKeepsClauseIdsAndMarksTheGoalProofIrrelevant () : unit =
    let certificate = Refutation.ofWords contradiction |> Pipelines.orFail
    Assert.Equal(NodeFlags.ProofIrrelevant, certificate.Nodes[0].Flags)

    match (obligationOf contradiction).Steps with
    | [| Add { ClauseId = ClauseId 3u; Literals = [||]; Hints = [| Rup(ClauseId 1u); Rup(ClauseId 2u) |] } |] -> ()
    | actual -> Assert.Fail $"%A{actual}"

[<Fact>]
let aDeletionKeepsItsClauseIds () : unit =
    let formula = Formulas.ofDimacs 2 [ [ 1 ]; [ -1 ]; [ 2 ] ]
    let proof =
        [ LratStep.DeleteClauses [ 3u ]
          LratStep.AddClause(4u, [], [ LratHint.Rup 1u; LratHint.Rup 2u ]) ]
    let words = LratObligation.create (Leana.Solvers.ObligationId 0u) formula proof |> Pipelines.orFail
    Assert.Equal(0u, Pipelines.verifyWords words)

    match (obligationOf words).Steps with
    | [| Delete [| ClauseId 3u |]; Add _ |] -> ()
    | actual -> Assert.Fail $"%A{actual}"

[<Fact>]
let theEmptyClauseFormulaKeepsItsTypedLiteralArrayShape () : unit =
    let formula = Formulas.ofDimacs 0 [ [] ]
    let proof = [ LratStep.AddClause(2u, [], [ LratHint.Rup 1u ]) ]
    let words = LratObligation.create (Leana.Solvers.ObligationId 0u) formula proof |> Pipelines.orFail
    let obligation = obligationOf words
    Assert.Equal(1u, obligation.MaxVarId)
    Assert.Equal<Literal[][]>([| [||] |], obligation.InitialClauses)
