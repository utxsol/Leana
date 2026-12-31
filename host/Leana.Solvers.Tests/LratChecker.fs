/// A small LRAT checker for one `.kcert` Section 3 obligation block.
///
/// It is independent of `Leana.Solvers`: it reads raw words by the wire specification and shares no
/// code or constants with the producer. It follows the "RUP and RAT Checking Rules" of `.kcert`
/// section 5 and the Stage 4 order of checks, and it reports the kernel's status codes.
/// A block is checked on its own, so any `obligation_id` is accepted and no words may follow it.
module Leana.Solvers.Tests.LratChecker

open System.Collections.Generic

/// What a checked obligation contained.
type Summary =
    { ObligationId: uint32
      MaxVariable: uint32
      InitialClauses: uint32 list list
      Additions: int
      Deletions: int
      /// Steps with at least one RAT marker.
      RatSteps: int }

type Rejection = { Code: uint32; Reason: string }

let truncatedStream = 0x0401u
let badOpOrVariable = 0x0403u
let clauseIdOrder = 0x0404u
let rupFailed = 0x0405u
let ratFailed = 0x0406u
let noEmptyClause = 0x0407u

exception private Rejected of Rejection

let private reject (code: uint32) (reason: string) : 'T = raise (Rejected { Code = code; Reason = reason })

type private Clauses = Dictionary<uint32, uint32 list>

type private Reader(words: uint32[]) =
    let mutable position = 0

    member _.AtEnd: bool = position = words.Length

    /// Fails unless this many words are left.
    member _.Require(count: uint64) : unit =
        if count > uint64 (words.Length - position) then
            reject truncatedStream "a record is truncated"

    member reader.Next() : uint32 =
        reader.Require 1UL
        position <- position + 1
        words[position - 1]

    member reader.Take(count: uint32) : uint32 list =
        reader.Require(uint64 count)
        [ for _ in 1u .. count -> reader.Next() ]

let private ratBit = 0x80000000u
let private isMarker (hint: uint32) : bool = hint >= ratBit
let private clauseIdOf (hint: uint32) : uint32 = hint &&& ~~~ratBit
let private negate (literal: uint32) : uint32 = literal ^^^ 1u

let private readClause (reader: Reader) (maxVariable: uint32) (count: uint32) : uint32 list =
    let clause = reader.Take count

    for literal in clause do
        if literal / 2u < 1u || literal / 2u > maxVariable then
            reject badOpOrVariable $"literal {literal} is out of range"

    clause

/// Applies hints until one is a conflict. Returns the literals known to be false, and whether there was a conflict.
let rec private propagate (failure: uint32) (clauses: Clauses) (falsified: Set<uint32>) (hints: uint32 list) =
    match hints with
    | [] -> falsified, false
    | hint :: rest ->
        match clauses[hint] |> List.distinct |> List.filter (fun literal -> not (falsified.Contains literal)) with
        | [] -> falsified, true
        | [ unit ] -> propagate failure clauses (falsified.Add(negate unit)) rest
        | _ -> reject failure $"clause {hint} has two or more literals that are not false"

/// Splits hints into the ones before the first RAT marker and one group per marker.
let private groupHints (hints: uint32 list) : uint32 list * (uint32 * uint32 list) list =
    let folder (hint: uint32) (current: uint32 list, groups: (uint32 * uint32 list) list) =
        if isMarker hint then [], (clauseIdOf hint, current) :: groups else hint :: current, groups

    List.foldBack folder hints ([], [])

/// A resolvent that is a tautology gets no exemption: its hints must reach a conflict like any other.
let private checkCandidate (clauses: Clauses) (pivot: uint32) falsified (candidate: uint32, hints: uint32 list) =
    if not (List.contains (negate pivot) clauses[candidate]) then
        reject ratFailed $"clause {candidate} does not contain the negated pivot"

    let others = clauses[candidate] |> List.filter (fun literal -> literal <> negate pivot)
    let assumed = Set.union falsified (Set.ofList others)

    if not (snd (propagate ratFailed clauses assumed hints)) then
        reject ratFailed $"the resolvent with clause {candidate} is not refuted"

let private checkCandidates (clauses: Clauses) pivot falsified (groups: (uint32 * uint32 list) list) : unit =
    let named = groups |> List.map fst |> Set.ofList

    for KeyValue(id, clause) in clauses do
        if List.contains (negate pivot) clause && not (named.Contains id) then
            reject ratFailed $"RAT candidate {id} is missing"

    List.iter (checkCandidate clauses pivot falsified) groups

let private checkRup (clauses: Clauses) (clause: uint32 list) (hints: uint32 list) : unit =
    if not (snd (propagate rupFailed clauses (Set.ofList clause) hints)) then
        reject rupFailed "the hints do not reach a conflict"

let private checkRat (clauses: Clauses) (clause: uint32 list) leading groups : unit =
    let falsified, conflict = propagate ratFailed clauses (Set.ofList clause) leading

    if not conflict then
        match clause with
        | [] -> reject ratFailed "the empty clause has no pivot"
        | pivot :: _ -> checkCandidates clauses pivot falsified groups

let private readAddition (reader: Reader) maxVariable (clauses: Clauses) (lastId: uint32) =
    let id = reader.Next()
    let literalCount = reader.Next()
    let hintCount = reader.Next()
    reader.Require(uint64 literalCount + uint64 hintCount)

    if id <= lastId || id >= ratBit then
        reject clauseIdOrder $"clause ID {id} is out of order"

    let clause = readClause reader maxVariable literalCount
    let hints = reader.Take hintCount

    for hint in hints do
        if not (clauses.ContainsKey(clauseIdOf hint)) then
            reject clauseIdOrder $"hint {clauseIdOf hint} is not active"

    id, clause, hints

/// Checks one addition. Returns its ID, whether it added the empty clause, and whether it is a RAT step.
let private addClause (reader: Reader) maxVariable (clauses: Clauses) (lastId: uint32) : uint32 * bool * bool =
    let id, clause, hints = readAddition reader maxVariable clauses lastId
    let isRat = List.exists isMarker hints

    if isRat then
        groupHints hints ||> checkRat clauses clause
    else
        checkRup clauses clause hints

    clauses.Add(id, clause)
    id, clause.IsEmpty, isRat

let private deleteClauses (reader: Reader) (clauses: Clauses) : int =
    let ids = reader.Take(reader.Next())

    for id in ids do
        if not (clauses.Remove id) then
            reject clauseIdOrder $"deleted clause {id} is not active"

    ids.Length

/// `endsEmpty` says whether the latest addition was the empty clause. Deletions may follow it.
let rec private checkSteps (reader: Reader) clauses (stepsLeft: uint32) lastId endsEmpty summary : Summary =
    if stepsLeft = 0u then
        if not endsEmpty then
            reject noEmptyClause "the final addition is not the empty clause"

        summary
    else
        match reader.Next() with
        | 1u ->
            let id, isEmpty, isRat = addClause reader summary.MaxVariable clauses lastId

            { summary with
                Additions = summary.Additions + 1
                RatSteps = summary.RatSteps + (if isRat then 1 else 0) }
            |> checkSteps reader clauses (stepsLeft - 1u) id isEmpty
        | 2u ->
            { summary with Deletions = summary.Deletions + deleteClauses reader clauses }
            |> checkSteps reader clauses (stepsLeft - 1u) lastId endsEmpty
        | op -> reject badOpOrVariable $"unknown op_word {op}"

let private checkBlock (words: uint32[]) : Summary =
    let reader = Reader words
    let obligation = reader.Next()
    let maxVariable = reader.Next()
    let clauseCount = reader.Next()
    let stepCount = reader.Next()

    if maxVariable < 1u || maxVariable > 262144u then
        reject badOpOrVariable $"max_var_id {maxVariable} is out of range"

    let initial = [ for _ in 1u .. clauseCount -> readClause reader maxVariable (reader.Next()) ]
    let clauses = Clauses()
    initial |> List.iteri (fun index clause -> clauses.Add(uint32 index + 1u, clause))

    let summary =
        { ObligationId = obligation
          MaxVariable = maxVariable
          InitialClauses = initial
          Additions = 0
          Deletions = 0
          RatSteps = 0 }
        |> checkSteps reader clauses stepCount clauseCount false

    if not reader.AtEnd then
        reject truncatedStream "words follow the block"

    summary

/// Checks one obligation block, start to end.
let check (words: uint32[]) : Result<Summary, Rejection> =
    try
        Ok(checkBlock words)
    with Rejected rejection ->
        Error rejection
