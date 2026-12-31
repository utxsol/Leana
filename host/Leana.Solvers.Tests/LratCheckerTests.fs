/// The checker must be able to say no, or its "yes" to CaDiCaL's proofs would mean nothing.
module Leana.Solvers.Tests.LratCheckerTests

open Leana.Solvers.Tests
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

/// All four clauses over two variables: unsatisfiable. Clause 5 mentions variable 3, for the RAT test.
let private square =
    [ [ pos 1u; pos 2u ]
      [ neg 1u; pos 2u ]
      [ pos 1u; neg 2u ]
      [ neg 1u; neg 2u ]
      [ neg 3u; pos 1u; pos 2u ] ]

let private assertRejects (reason: string) (words: uint32[]) : unit =
    match LratChecker.check words with
    | Ok summary -> Assert.Fail $"accepted: %A{summary}"
    | Error actual -> Assert.Equal(reason, actual)

let private unitThenEmpty = [ add 6u [ pos 1u ] [ 1u; 3u ]; add 7u [] [ 6u; 2u; 4u ] ]

[<Fact>]
let ``a correct RUP proof is accepted`` () =
    match LratChecker.check (block 3u square unitThenEmpty) with
    | Ok summary -> Assert.Equal((2, 0, 0), (summary.Additions, summary.Deletions, summary.RatSteps))
    | Error reason -> Assert.Fail reason

[<Fact>]
let ``a correct RAT step is accepted`` () =
    // Clause (3 or 1) does not follow by RUP. Its only resolvent on 3 is clause 1.
    let steps = [ add 6u [ pos 3u; pos 1u ] [ rat 5u; 1u ]; add 7u [ pos 1u ] [ 1u; 3u ]; add 8u [] [ 7u; 2u; 4u ] ]

    match LratChecker.check (block 3u square steps) with
    | Ok summary -> Assert.Equal(1, summary.RatSteps)
    | Error reason -> Assert.Fail reason

[<Fact>]
let ``a RAT step that omits a candidate is rejected`` () =
    let clauses = square @ [ [ neg 3u; neg 1u ] ]
    let steps = [ add 7u [ pos 3u; pos 1u ] [ rat 5u; 1u ] ]
    assertRejects "RAT candidate 6 is missing" (block 3u clauses steps)

[<Fact>]
let ``a RAT step with the wrong pivot first is rejected`` () =
    let steps = [ add 6u [ pos 1u; pos 3u ] [ rat 5u; 1u ] ]
    assertRejects "RAT candidate 2 is missing" (block 3u square steps)

[<Fact>]
let ``a missing hint is rejected`` () =
    assertRejects "RUP hints do not end in a conflict" (block 3u square [ add 6u [ pos 1u ] [ 1u ] ])

[<Fact>]
let ``hints in the wrong order are rejected`` () =
    assertRejects "clause 2 is neither a unit nor a conflict" (block 3u square [ add 6u [] [ 2u; 1u ] ])

[<Fact>]
let ``a hint that names a deleted clause is rejected`` () =
    assertRejects "clause 1 is not active" (block 3u square [ delete [ 1u ]; add 6u [ pos 1u ] [ 1u; 3u ] ])

[<Fact>]
let ``deleting a clause twice is rejected`` () =
    assertRejects "deleted clause 1 is not active" (block 3u square [ delete [ 1u; 1u ] ])

[<Fact>]
let ``a clause ID that does not increase is rejected`` () =
    assertRejects "clause ID 5 is out of order" (block 3u square [ add 5u [ pos 1u ] [ 1u; 3u ] ])

[<Fact>]
let ``a proof that stops before the empty clause is rejected`` () =
    assertRejects "the last added clause is not empty" (block 3u square [ add 6u [ pos 1u ] [ 1u; 3u ] ])

[<Fact>]
let ``a proof cut short is rejected`` () =
    let words = block 3u square unitThenEmpty
    assertRejects "truncated" words[.. words.Length - 2]

[<Fact>]
let ``variable zero is rejected`` () =
    assertRejects "literal 1 is out of range" (block 3u [ [ 1u ] ] unitThenEmpty)
