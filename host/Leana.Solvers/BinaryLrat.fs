namespace Leana.Solvers

/// One antecedent of an Add Clause step.
[<Struct; RequireQualifiedAccess>]
type LratHint =
    /// Propagate a unit from this clause.
    | Rup of rupClause: uint32
    /// Start refuting the resolvent with this clause, which contains the negated pivot.
    | Rat of ratClause: uint32

[<RequireQualifiedAccess>]
type LratStep =
    | AddClause of id: uint32 * literals: Literal list * hints: LratHint list
    | DeleteClauses of ids: uint32 list

/// Why solver output is not a proof that `.kcert` can hold. Offsets are byte offsets into the proof.
[<RequireQualifiedAccess>]
type ProofError =
    | Truncated of offset: int
    | UnknownRecord of offset: int * tag: byte
    | NumberTooLarge of offset: int
    | LiteralOutOfRange of value: uint64
    | ClauseIdOutOfRange of value: uint64
    | ClauseIdNotIncreasing of id: uint32
    /// The step has no hints. `.kcert` requires at least one, so a RAT step on a fresh variable cannot be written.
    | HintlessStep of id: uint32
    | EmptyDeletion
    | NoEmptyClause
    | ObligationTooLarge of words: int64

/// Reads the binary LRAT format that CaDiCaL 3.0.1 writes.
///
/// A proof is a run of records. `a` starts an addition: the clause ID, the literals, 0, the hints, 0.
/// `d` starts a deletion: the clause IDs, 0. Every number is a little-endian base-128 varint of
/// `2 * magnitude + sign`. That includes clause IDs; a negative hint marks a RAT candidate.
module BinaryLrat =

    [<Literal>]
    let private AddTag = 0x61uy

    [<Literal>]
    let private DeleteTag = 0x64uy

    /// Base-128 digits: seven bits of value and one continuation bit.
    [<Literal>]
    let private DigitBits = 7

    [<Literal>]
    let private DigitMask = 0x7Fuy

    /// Nine digits hold any 63-bit number, far more than a legal ID needs.
    [<Literal>]
    let private MaxShift = 56

    let rec private readDigits (proof: byte[]) (start: int) (position: int) (shift: int) (value: uint64) =
        if position >= proof.Length then
            Error(ProofError.Truncated start)
        elif shift > MaxShift then
            Error(ProofError.NumberTooLarge start)
        else
            let digit = proof[position]
            let value = value ||| (uint64 (digit &&& DigitMask) <<< shift)

            if digit > DigitMask then
                readDigits proof start (position + 1) (shift + DigitBits) value
            else
                Ok struct (value, position + 1)

    let private readNumber (proof: byte[]) (position: int) = readDigits proof position position 0 0UL

    /// Reads numbers up to a terminating zero and converts each one.
    let rec private readList (convert: uint64 -> Result<'T, ProofError>) proof (position: int) (items: 'T list) =
        match readNumber proof position with
        | Error error -> Error error
        | Ok(struct (0UL, next)) -> Ok struct (List.rev items, next)
        | Ok(struct (value, next)) ->
            match convert value with
            | Error error -> Error error
            | Ok item -> readList convert proof next (item :: items)

    let private isNegative (value: uint64) : bool = value % 2UL = 1UL

    let private toLiteral (value: uint64) : Result<Literal, ProofError> =
        let polarity = if isNegative value then Polarity.Negative else Polarity.Positive

        if value / 2UL > uint64 KcertLrat.MaxVariableId then
            Error(ProofError.LiteralOutOfRange value)
        else
            Literal.create (int (value / 2UL)) polarity
            |> Result.mapError (fun _ -> ProofError.LiteralOutOfRange value)

    let private toMagnitude (value: uint64) : Result<uint32, ProofError> =
        let magnitude = value / 2UL

        if magnitude < 1UL || magnitude > uint64 KcertLrat.MaxClauseId then
            Error(ProofError.ClauseIdOutOfRange value)
        else
            Ok(uint32 magnitude)

    let private toClauseId (value: uint64) : Result<uint32, ProofError> =
        if isNegative value then Error(ProofError.ClauseIdOutOfRange value) else toMagnitude value

    let private toHint (value: uint64) : Result<LratHint, ProofError> =
        toMagnitude value |> Result.map (if isNegative value then LratHint.Rat else LratHint.Rup)

    let private readAddition (proof: byte[]) (position: int) =
        readNumber proof position
        |> Result.bind (fun (struct (value, next)) -> toClauseId value |> Result.map (fun id -> struct (id, next)))
        |> Result.bind (fun (struct (id, next)) ->
            readList toLiteral proof next []
            |> Result.bind (fun (struct (literals, next)) ->
                readList toHint proof next []
                |> Result.map (fun (struct (hints, next)) -> struct (LratStep.AddClause(id, literals, hints), next))))

    let private readDeletion (proof: byte[]) (position: int) =
        readList toClauseId proof position []
        |> Result.map (fun (struct (ids, next)) -> struct (LratStep.DeleteClauses ids, next))

    let private readRecord (proof: byte[]) (position: int) =
        match proof[position] with
        | AddTag -> readAddition proof (position + 1)
        | DeleteTag -> readDeletion proof (position + 1)
        | tag -> Error(ProofError.UnknownRecord(position, tag))

    /// Reads a whole proof. Every byte must belong to a record.
    let parse (proof: byte[]) : Result<LratStep list, ProofError> =
        let rec loop (position: int) (steps: LratStep list) =
            if position = proof.Length then
                Ok(List.rev steps)
            else
                match readRecord proof position with
                | Ok(struct (step, next)) -> loop next (step :: steps)
                | Error error -> Error error

        loop 0 []
