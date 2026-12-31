/// The checker must be able to say no, or its "yes" to CaDiCaL's proofs would mean nothing.
/// The tests follow the "RUP and RAT Checking Rules" of `.kcert` section 5 one by one.
module Leana.Solvers.Tests.LratCheckerTests

open Leana.Solvers.Tests
open Leana.Solvers.Tests.LratChecker
open Xunit

let private pos (variable: uint32) : uint32 = 2u * variable
let private neg (variable: uint32) : uint32 = 2u * variable + 1u
let private rat (clause: uint32) : uint32 = 0x80000000u ||| clause

let private block (maxVariable: uint32) (clauses: uint32 list list) (steps: uint32 list list) : uint32[] =
    [ [ 0u; maxVariable; uint32 clauses.Length; uint32 steps.Length ]
      yield! clauses |> List.map (fun clause -> uint32 clause.Length :: clause)
      yield! steps ]
    |> List.concat
    |> Array.ofList

let private add (id: uint32) (clause: uint32 list) (hints: uint32 list) : uint32 list =
    [ 1u; id; uint32 clause.Length; uint32 hints.Length ] @ clause @ hints

let private delete (ids: uint32 list) : uint32 list = 2u :: uint32 ids.Length :: ids

/// Clauses 1 to 4 are all four over two variables, so they are unsatisfiable. Clause 5 is a RAT
/// candidate for pivot 3, and so is clause 6, whose resolvent with a clause holding 1 is a tautology.
let private formula =
    [ [ pos 1u; pos 2u ]
      [ neg 1u; pos 2u ]
      [ pos 1u; neg 2u ]
      [ neg 1u; neg 2u ]
      [ neg 3u; pos 1u; pos 2u ]
      [ neg 3u; neg 1u ] ]

/// Derives (1), then the empty clause. `first` is the ID to use for (1).
let private refutation (first: uint32) : uint32 list list =
    [ add first [ pos 1u ] [ 1u; 3u ]; add (first + 1u) [] [ first; 2u; 4u ] ]

let private assertAccepts (ratSteps: int) (steps: uint32 list list) : unit =
    match check (block 3u formula steps) with
    | Ok summary -> Assert.Equal(ratSteps, summary.RatSteps)
    | Error rejection -> Assert.Fail $"%A{rejection}"

let private assertBlockRejected (code: uint32) (reason: string) (words: uint32[]) : unit =
    match check words with
    | Ok summary -> Assert.Fail $"accepted: %A{summary}"
    | Error rejection -> Assert.Equal({ Code = code; Reason = reason }, rejection)

let private assertRejects (code: uint32) (reason: string) (steps: uint32 list list) : unit =
    assertBlockRejected code reason (block 3u formula steps)

// RUP steps

[<Fact>]
let ``a correct RUP proof is accepted`` () = assertAccepts 0 (refutation 7u)

[<Fact>]
let ``hints that stop short of a conflict fail with 0x0405`` () =
    assertRejects rupFailed "the hints do not reach a conflict" [ add 7u [ pos 1u ] [ 1u ] ]

[<Fact>]
let ``a step without hints fails with 0x0405`` () =
    assertRejects rupFailed "the hints do not reach a conflict" [ add 7u [ pos 1u ] [] ]

[<Fact>]
let ``a hint with two literals that are not false fails the step`` () =
    assertRejects rupFailed "clause 2 has two or more literals that are not false" [ add 7u [] [ 2u; 1u ] ]

[<Fact>]
let ``a hint with two literals that are not false fails even if one is known to be true`` () =
    // After hint 1, literal 2 is true. Clause 2 holds it, and also -1, which is not false either.
    let steps = [ add 7u [ pos 1u ] [ 1u; 2u; 3u ] ]
    assertRejects rupFailed "clause 2 has two or more literals that are not false" steps

[<Fact>]
let ``a hint whose only literal that is not false is already true changes nothing`` () =
    assertAccepts 0 [ add 7u [ pos 1u ] [ 1u; 1u; 3u ]; add 8u [] [ 7u; 2u; 4u ] ]

[<Fact>]
let ``hints after a conflict are not applied`` () =
    // Clause 6 would fail the step, because neither of its literals is false.
    assertAccepts 0 [ add 7u [ pos 1u ] [ 1u; 3u; 6u ]; add 8u [] [ 7u; 2u; 4u ] ]

[<Fact>]
let ``hints after a conflict must still name active clauses`` () =
    assertRejects clauseIdOrder "hint 99 is not active" [ add 7u [ pos 1u ] [ 1u; 3u; 99u ] ]

[<Fact>]
let ``hint IDs are checked before any hint is applied`` () =
    assertRejects clauseIdOrder "hint 99 is not active" [ add 7u [] [ 1u; 99u ] ]

[<Fact>]
let ``both literals of a tautological added clause start out false`` () =
    // If only 1 were false, clause 4 would not be a conflict here.
    assertAccepts 0 (add 7u [ pos 1u; neg 1u ] [ 1u; 4u ] :: refutation 8u)

[<Fact>]
let ``repeated literals count once`` () =
    let clauses = [ [ pos 1u; pos 1u ]; [ neg 1u; neg 1u ] ]

    match check (block 1u clauses [ add 3u [] [ 1u; 2u ] ]) with
    | Ok _ -> ()
    | Error rejection -> Assert.Fail $"%A{rejection}"

// RAT steps

let private missingCandidate = add 7u [ pos 3u; pos 1u ] [ rat 5u; 1u ]
let private correctRat = add 7u [ pos 3u; pos 1u ] [ rat 5u; 1u; rat 6u; 1u; 3u ]

[<Fact>]
let ``a correct RAT step is accepted`` () = assertAccepts 1 (correctRat :: refutation 8u)

[<Fact>]
let ``a tautological resolvent still needs hints that reach a conflict`` () =
    let steps = [ add 7u [ pos 3u; pos 1u ] [ rat 5u; 1u; rat 6u ] ]
    assertRejects ratFailed "the resolvent with clause 6 is not refuted" steps

[<Fact>]
let ``a RAT step that omits a candidate fails with 0x0406`` () =
    assertRejects ratFailed "RAT candidate 6 is missing" [ missingCandidate ]

[<Fact>]
let ``a deleted candidate need not be named`` () =
    assertAccepts 1 (delete [ 6u ] :: missingCandidate :: refutation 8u)

[<Fact>]
let ``the pivot is the first literal, so another order fails with 0x0406`` () =
    let steps = [ add 7u [ pos 1u; pos 3u ] [ rat 5u; 1u; rat 6u; 1u; 3u ] ]
    assertRejects ratFailed "RAT candidate 2 is missing" steps

[<Fact>]
let ``a marker for a clause without the negated pivot fails with 0x0406`` () =
    let steps = [ add 7u [ pos 3u; pos 1u ] [ rat 5u; 1u; rat 6u; 1u; 3u; rat 1u; 1u ] ]
    assertRejects ratFailed "clause 1 does not contain the negated pivot" steps

[<Fact>]
let ``a conflict before the first marker makes a RAT step succeed`` () =
    // The marker names no candidate and the real ones are missing, but nothing after the conflict counts.
    assertAccepts 1 [ add 7u [ pos 1u ] [ 1u; 3u; rat 5u ]; add 8u [] [ 7u; 2u; 4u ] ]

[<Fact>]
let ``a hint that fails before the first marker fails with 0x0406, not 0x0405`` () =
    let steps = [ add 7u [ pos 3u ] [ 1u; rat 5u ] ]
    assertRejects ratFailed "clause 1 has two or more literals that are not false" steps

[<Fact>]
let ``an empty clause cannot be a RAT step`` () =
    assertRejects ratFailed "the empty clause has no pivot" [ add 7u [] [ rat 5u ] ]

[<Fact>]
let ``a marker for an inactive clause fails with 0x0404`` () =
    assertRejects clauseIdOrder "hint 99 is not active" [ add 7u [ pos 3u ] [ rat 99u ] ]

// Deletions, IDs, literals and framing

[<Fact>]
let ``a hint that names a deleted clause is rejected`` () =
    assertRejects clauseIdOrder "hint 1 is not active" [ delete [ 1u ]; add 7u [ pos 1u ] [ 1u; 3u ] ]

[<Fact>]
let ``deleting a clause twice in one step is rejected`` () =
    assertRejects clauseIdOrder "deleted clause 1 is not active" [ delete [ 1u; 1u ] ]

[<Fact>]
let ``a deletion of nothing is accepted`` () = assertAccepts 0 (delete [] :: refutation 7u)

[<Fact>]
let ``a clause ID that does not increase is rejected`` () =
    assertRejects clauseIdOrder "clause ID 6 is out of order" [ add 6u [ pos 1u ] [ 1u; 3u ] ]

[<Fact>]
let ``deletions may follow the empty clause`` () = assertAccepts 0 (refutation 7u @ [ delete [ 1u; 2u ] ])

[<Fact>]
let ``a proof whose final addition is not empty fails with 0x0407`` () =
    let reason = "the final addition is not the empty clause"
    assertRejects noEmptyClause reason [ add 7u [ pos 1u ] [ 1u; 3u ] ]
    assertRejects noEmptyClause reason (refutation 7u @ [ add 9u [ pos 1u ] [ 8u ] ])
    assertRejects noEmptyClause reason [ delete [ 1u ] ]
    assertRejects noEmptyClause reason []

[<Fact>]
let ``a proof cut short is rejected`` () =
    let words = block 3u formula (refutation 7u)
    assertBlockRejected truncatedStream "a record is truncated" words[.. words.Length - 2]

[<Fact>]
let ``literals of variable zero or above max_var_id are rejected in clauses and in steps`` () =
    for literal in [ 0u; 1u; pos 4u; neg 4u ] do
        let reason = $"literal {literal} is out of range"
        assertBlockRejected badOpOrVariable reason (block 3u [ [ literal ] ] [])
        assertRejects badOpOrVariable reason [ add 7u [ literal ] [ 1u ] ]

[<Fact>]
let ``an unknown op_word is rejected`` () =
    for op in [ 0u; 3u; 0x00010001u ] do
        assertRejects badOpOrVariable $"unknown op_word {op}" [ [ op ] ]
