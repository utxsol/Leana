/// Conversion of hand-written binary LRAT, byte by byte.
module Leana.Solvers.Tests.BinaryLratTests

open Leana.Solvers
open Leana.Solvers.Tests
open Leana.Solvers.Tests.Formulas
open Xunit

/// Writes `2 * magnitude + sign` in base 128, as CaDiCaL does.
let private number (value: int64) : byte list =
    let rec digits (rest: uint64) : byte list =
        if rest < 128UL then [ byte rest ] else byte (rest % 128UL + 128UL) :: digits (rest / 128UL)

    digits (2UL * uint64 (abs value) + (if value < 0L then 1UL else 0UL))

let private numbers (values: int64 list) : byte list = List.collect number values @ [ 0uy ]

let private add (id: int64) (literals: int64 list) (hints: int64 list) : byte list =
    byte 'a' :: number id @ numbers literals @ numbers hints

let private delete (ids: int64 list) : byte list = byte 'd' :: numbers ids

let private convertBytes (formula: Cnf) (proof: byte list) : Result<uint32[], ProofError> =
    BinaryLrat.parse (Array.ofList proof) |> Result.bind (LratObligation.create (ObligationId 7u) formula)

let private convert (formula: Cnf) (records: byte list list) : Result<uint32[], ProofError> =
    convertBytes formula (List.concat records)

/// Unsatisfiable. Clause 5 gives the RAT test a candidate.
let private square = ofDimacs 3 [ [ 1; 2 ]; [ -1; 2 ]; [ 1; -2 ]; [ -1; -2 ]; [ -3; 1; 2 ] ]

let private assertFails (expected: ProofError) (result: Result<uint32[], ProofError>) : unit =
    match result with
    | Error error -> Assert.Equal(expected, error)
    | Ok words -> Assert.Fail $"converted: %A{words}"

[<Fact>]
let ``additions and deletions become the exact kcert words, in order`` () =
    let formula = ofDimacs 1 [ [ 1 ]; [ -1 ]; [ 1 ] ]

    let expected =
        [| 7u; 1u; 3u; 2u // obligation 7, one variable, three clauses, two steps
           1u; 2u // (1)
           1u; 3u // (-1)
           1u; 2u // (1)
           2u; 1u; 3u // delete clause 3
           1u; 4u; 0u; 2u; 1u; 2u |] // add clause 4, empty, hints 1 and 2

    match convert formula [ delete [ 3L ]; add 4L [] [ 1L; 2L ] ] with
    | Ok words -> Assert.Equal<uint32[]>(expected, words)
    | Error error -> Assert.Fail $"%A{error}"

[<Fact>]
let ``a negative hint becomes a RAT marker, keeps its place, and the proof checks`` () =
    let records = [ add 6L [ 3L; 1L ] [ -5L; 1L ]; add 7L [ 1L ] [ 1L; 3L ]; add 8L [] [ 7L; 2L; 4L ] ]

    match convert square records with
    | Error error -> Assert.Fail $"%A{error}"
    | Ok words ->
        let firstStep = 4 + 4 * 3 + 4
        Assert.Equal<uint32[]>([| 1u; 6u; 2u; 2u; 6u; 2u; 0x80000005u; 1u |], words[firstStep .. firstStep + 7])

        match LratChecker.check words with
        | Ok summary -> Assert.Equal(1, summary.RatSteps)
        | Error rejection -> Assert.Fail $"%A{rejection}"

[<Fact>]
let ``numbers of several bytes are read in full`` () =
    let formula = ofDimacs 262_144 [ [ 262_144 ]; [ -262_144 ] ]

    match convert formula [ add 2_147_483_647L [] [ 1L; 2L ] ] with
    | Ok words -> Assert.Contains(2_147_483_647u, words)
    | Error error -> Assert.Fail $"%A{error}"

[<Fact>]
let ``steps after the empty clause are dropped`` () =
    let refuted = add 6L [] [ 1L ]

    match convert square [ refuted ], convert square [ refuted; delete [ 1L ]; add 7L [ 1L ] [ 6L ] ] with
    | Ok expected, Ok actual -> Assert.Equal<uint32[]>(expected, actual)
    | other -> Assert.Fail $"%A{other}"

[<Fact>]
let ``max_var_id covers variables that only the proof uses`` () =
    let formula = ofDimacs 1 [ [ 1 ]; [ -1 ] ]

    match convert formula [ add 3L [ 9L; 1L ] [ 1L ]; add 4L [] [ 1L; 2L ] ] with
    | Ok words -> Assert.Equal(9u, words[1])
    | Error error -> Assert.Fail $"%A{error}"

[<Fact>]
let ``a step without hints is refused, because kcert cannot express it`` () =
    assertFails (ProofError.HintlessStep 6u) (convert square [ add 6L [ 3L; 1L ] []; add 7L [] [ 6L ] ])

[<Fact>]
let ``a proof without the empty clause is refused`` () =
    assertFails ProofError.NoEmptyClause (convert square [ add 6L [ 1L ] [ 1L; 3L ] ])
    assertFails ProofError.NoEmptyClause (convert square [])

[<Fact>]
let ``clause IDs that reuse an initial or earlier ID are refused`` () =
    assertFails (ProofError.ClauseIdNotIncreasing 5u) (convert square [ add 5L [] [ 1L ] ])

    let repeated = [ add 6L [ 1L ] [ 1L; 3L ]; add 6L [] [ 6L ] ]
    assertFails (ProofError.ClauseIdNotIncreasing 6u) (convert square repeated)

[<Fact>]
let ``clause IDs of 2^31 and above are refused`` () =
    assertFails (ProofError.ClauseIdOutOfRange 0x100000000UL) (convert square [ add 0x80000000L [] [ 1L ] ])

[<Fact>]
let ``hand-built steps cannot name a clause ID of 2^31 or more`` () =
    let tooLarge = 0x80000005u
    let refused (proof: LratStep list) =
        let words = LratObligation.create (ObligationId 0u) square proof
        assertFails (ProofError.ClauseIdOutOfRange(uint64 tooLarge)) words

    refused [ LratStep.AddClause(tooLarge, [], [ LratHint.Rup 1u ]) ]
    refused [ LratStep.AddClause(6u, [], [ LratHint.Rup tooLarge ]) ]
    refused [ LratStep.AddClause(6u, [], [ LratHint.Rat tooLarge ]) ]
    refused [ LratStep.DeleteClauses [ tooLarge ]; LratStep.AddClause(6u, [], [ LratHint.Rup 1u ]) ]

[<Fact>]
let ``negative clause IDs are refused where only a hint may be negative`` () =
    assertFails (ProofError.ClauseIdOutOfRange 13UL) (convert square [ add -6L [] [ 1L ] ])
    assertFails (ProofError.ClauseIdOutOfRange 3UL) (convert square [ delete [ -1L ]; add 6L [] [ 1L ] ])

[<Fact>]
let ``literals above the variable limit are refused`` () =
    assertFails (ProofError.LiteralOutOfRange 524_290UL) (convert square [ add 6L [ 262_145L ] [ 1L ] ])

[<Fact>]
let ``an empty deletion is kept, because kcert allows it`` () =
    match convert square [ delete []; add 6L [] [ 1L ] ] with
    | Ok words -> Assert.Equal<uint32[]>([| 2u; 0u; 1u; 6u; 0u; 1u; 1u |], words[words.Length - 7 ..])
    | Error error -> Assert.Fail $"%A{error}"

[<Fact>]
let ``bytes that are not a record are refused`` () =
    let trailing = add 6L [] [ 1L ] @ List.map byte (List.ofSeq "s UNSATISFIABLE\n")
    assertFails (ProofError.UnknownRecord(5, byte 's')) (convertBytes square trailing)

[<Fact>]
let ``an endless number is refused`` () =
    assertFails (ProofError.NumberTooLarge 1) (convertBytes square (byte 'a' :: List.replicate 100 0xFFuy))

[<Fact>]
let ``every truncation of a proof is refused`` () =
    let proof = List.concat [ add 6L [ 1L ] [ 1L; 3L ]; delete [ 1L; 3L ]; add 7L [] [ 6L; 2L; 4L ] ]

    for length in 0 .. proof.Length - 1 do
        match convertBytes square (List.truncate length proof) with
        | Error(ProofError.Truncated _ | ProofError.NoEmptyClause) -> ()
        | other -> Assert.Fail $"{length} bytes: %A{other}"
