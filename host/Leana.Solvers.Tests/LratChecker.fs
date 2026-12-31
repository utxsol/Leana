/// A small LRAT checker for `.kcert` v1.0 Section 3 obligation blocks.
///
/// It is independent of `Leana.Solvers`: it reads raw words by the wire specification and shares no
/// code or constants with the producer. It is stricter than the format needs. Every hint must be a
/// unit or a conflict when it is used, and no hint may be left over.
module Leana.Solvers.Tests.LratChecker

open System.Collections.Generic

/// What a checked obligation contained.
type Summary =
    { ObligationId: uint32
      MaxVariable: uint32
      InitialClauses: uint32 list list
      Additions: int
      Deletions: int
      RatSteps: int }

exception private Rejected of string

let private reject (reason: string) : 'T = raise (Rejected reason)

type private Reader(words: uint32[]) =
    let mutable position = 0

    member _.AtEnd: bool = position = words.Length

    member _.Next() : uint32 =
        if position >= words.Length then
            reject "truncated"

        position <- position + 1
        words[position - 1]

    member reader.Take(count: uint32) : uint32 list =
        if int64 count > int64 (words.Length - position) then
            reject "truncated"

        [ for _ in 1u .. count -> reader.Next() ]

let private ratBit = 0x80000000u
let private negate (literal: uint32) : uint32 = literal ^^^ 1u

let private readClause (reader: Reader) (maxVariable: uint32) (count: uint32) : uint32 list =
    let clause = reader.Take count

    for literal in clause do
        if literal / 2u < 1u || literal / 2u > maxVariable then
            reject $"literal {literal} is out of range"

    clause

let private findActive (clauses: Dictionary<uint32, uint32 list>) (id: uint32) : uint32 list =
    match clauses.TryGetValue id with
    | true, clause -> clause
    | false, _ -> reject $"clause {id} is not active"

/// Follows RUP hints from a set of literals taken as true. Returns whether they end in a conflict.
let rec private propagate clauses (truths: Set<uint32>) (hints: uint32 list) : Set<uint32> * bool =
    match hints with
    | [] -> truths, false
    | hint :: rest ->
        let clause = findActive clauses hint |> List.distinct

        match clause |> List.filter (fun literal -> not (truths.Contains(negate literal))) with
        | [] when rest.IsEmpty -> truths, true
        | [] -> reject $"hints are left over after the conflict in clause {hint}"
        | [ unit ] when not (truths.Contains unit) -> propagate clauses (truths.Add unit) rest
        | _ -> reject $"clause {hint} is neither a unit nor a conflict"

/// Splits hints into the leading RUP hints and one group per RAT marker.
let private groupHints (hints: uint32 list) : uint32 list * (uint32 * uint32 list) list =
    let folder (hint: uint32) (current: uint32 list, groups: (uint32 * uint32 list) list) =
        if hint >= ratBit then [], (hint - ratBit, current) :: groups else hint :: current, groups

    List.foldBack folder hints ([], [])

let private checkCandidate clauses (pivot: uint32) (truths: Set<uint32>) (candidate: uint32, hints: uint32 list) =
    let clause = findActive clauses candidate

    if not (List.contains (negate pivot) clause) then
        reject $"clause {candidate} does not contain the negated pivot"

    let others = clause |> List.filter (fun literal -> literal <> negate pivot)

    // A resolvent that repeats a literal both ways is a tautology and needs no refutation.
    if not (others |> List.exists truths.Contains) then
        let assumed = others |> List.fold (fun known literal -> Set.add (negate literal) known) truths

        if not (snd (propagate clauses assumed hints)) then
            reject $"the resolvent with clause {candidate} is not refuted"

let private checkRat (clauses: Dictionary<uint32, uint32 list>) pivot truths (groups: (uint32 * uint32 list) list) =
    let named = groups |> List.map fst |> Set.ofList

    for KeyValue(id, clause) in clauses do
        if List.contains (negate pivot) clause && not (named.Contains id) then
            reject $"RAT candidate {id} is missing"

    List.iter (checkCandidate clauses pivot truths) groups

/// Returns whether the step needed RAT.
let private checkAddition clauses (clause: uint32 list) (hints: uint32 list) : bool =
    let negated = clause |> List.map negate |> Set.ofList
    let leading, groups = groupHints hints
    let truths, conflict = propagate clauses negated leading

    match clause, groups with
    | _, [] when conflict -> false
    | _, [] -> reject "RUP hints do not end in a conflict"
    | [], _ -> reject "the empty clause has no pivot"
    | pivot :: _, _ ->
        if conflict then
            reject "RAT hints follow a conflict"

        checkRat clauses pivot truths groups
        true

let private addClause (reader: Reader) maxVariable (clauses: Dictionary<uint32, uint32 list>) (lastId: uint32) =
    let id = reader.Next()

    if id <= lastId || id >= ratBit then
        reject $"clause ID {id} is out of order"

    let literalCount = reader.Next()
    let hintCount = reader.Next()

    if hintCount = 0u then
        reject "a step has no hints"

    let clause = readClause reader maxVariable literalCount
    let usedRat = checkAddition clauses clause (reader.Take hintCount)
    clauses.Add(id, clause)
    id, clause.IsEmpty, usedRat

let private deleteClauses (reader: Reader) (clauses: Dictionary<uint32, uint32 list>) : int =
    let ids = reader.Take(reader.Next())

    for id in ids do
        if not (clauses.Remove id) then
            reject $"deleted clause {id} is not active"

    ids.Length

let rec private checkSteps reader (clauses: Dictionary<uint32, uint32 list>) (stepsLeft: uint32) lastId proved summary =
    if stepsLeft = 0u then
        if not proved then
            reject "the last added clause is not empty"

        if not (reader: Reader).AtEnd then
            reject "words are left over"

        summary
    else
        match reader.Next() with
        | 1u ->
            let id, isEmpty, usedRat = addClause reader summary.MaxVariable clauses lastId

            { summary with
                Additions = summary.Additions + 1
                RatSteps = summary.RatSteps + (if usedRat then 1 else 0) }
            |> checkSteps reader clauses (stepsLeft - 1u) id isEmpty
        | 2u ->
            { summary with Deletions = summary.Deletions + deleteClauses reader clauses }
            |> checkSteps reader clauses (stepsLeft - 1u) lastId proved
        | op -> reject $"unknown op_word {op}"

let private checkBlock (words: uint32[]) : Summary =
    let reader = Reader words
    let obligation = reader.Next()
    let maxVariable = reader.Next()
    let clauseCount = reader.Next()
    let stepCount = reader.Next()

    if maxVariable < 1u || maxVariable > 262144u then
        reject $"max_var_id {maxVariable} is out of range"

    let initial = [ for _ in 1u .. clauseCount -> readClause reader maxVariable (reader.Next()) ]
    let clauses = Dictionary<uint32, uint32 list>()
    initial |> List.iteri (fun index clause -> clauses.Add(uint32 index + 1u, clause))

    { ObligationId = obligation
      MaxVariable = maxVariable
      InitialClauses = initial
      Additions = 0
      Deletions = 0
      RatSteps = 0 }
    |> checkSteps reader clauses stepCount clauseCount false

/// Checks one obligation block, start to end.
let check (words: uint32[]) : Result<Summary, string> =
    try
        Ok(checkBlock words)
    with Rejected reason ->
        Error reason
