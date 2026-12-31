module Leana.LratCertificate.Tests.RatTests

open Leana.LratCertificate
open Leana.Solvers
open Leana.Solvers.Tests
open Leana.Wire
open Xunit

let private literal variable polarity = Pipelines.orFail (Literal.create variable polarity)

let ratHints =
    [ LratHint.Rat 5u
      LratHint.Rup 1u
      LratHint.Rat 6u
      LratHint.Rup 3u ]

let private ratProof (firstStepHints: LratHint list) : uint32[] =
    let formula =
        [ [ 1; 2 ]; [ 1; -2 ]; [ -1; 2 ]; [ -1; -2 ]; [ -3; 1 ]; [ -3; -1; 2 ] ]
        |> Formulas.ofDimacs 3

    let clause = [ literal 3 Polarity.Positive; literal 2 Polarity.Positive ]
    let steps =
        [ LratStep.AddClause(7u, clause, firstStepHints)
          LratStep.AddClause(8u, [ literal 1 Polarity.Positive ], [ LratHint.Rup 1u; LratHint.Rup 2u ])
          LratStep.AddClause(9u, [], [ LratHint.Rup 8u; LratHint.Rup 3u; LratHint.Rup 4u ]) ]
    LratObligation.create (Leana.Solvers.ObligationId 0u) formula steps |> Pipelines.orFail

let ratRefutation: uint32[] = ratProof ratHints

/// The same proof without the hints for its second RAT candidate, clause 6.
let omittedCandidateRefutation: uint32[] = ratProof (List.take 2 ratHints)

[<Fact>]
let aValidRatStepDischargesThroughBothKernels () : unit =
    let summary = Pipelines.reference ratRefutation
    Assert.Equal(1, summary.RatSteps)
    Assert.Equal(0u, Pipelines.verifyWords ratRefutation)

    let obligation = Refutation.ofWords ratRefutation |> Pipelines.orFail |> _.Obligations |> Array.exactlyOne
    match obligation.Steps with
    | [| Add { Literals = [| Positive(VarId 3u); Positive(VarId 2u) |]
               Hints = [| RatMarker(ClauseId 5u); Rup(ClauseId 1u); RatMarker(ClauseId 6u); Rup(ClauseId 3u) |] }; Add _; Add _ |] -> ()
    | actual -> Assert.Fail $"%A{actual}"
