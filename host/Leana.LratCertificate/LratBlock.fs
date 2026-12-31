namespace Leana.LratCertificate

open Leana.Solvers
open Leana.Wire

/// A structural fault in one untrusted Section 3 obligation block.
[<RequireQualifiedAccess>]
type BlockError =
    | Truncated of word: int * required: uint64 * remaining: int
    | ObligationId of expected: uint32 * actual: uint32
    | MaxVariable of word: int * actual: uint32
    | UnknownOperation of word: int * actual: uint32
    | Literal of word: int * actual: uint32 * maxVariable: uint32
    | LeftoverWords of count: int

type private ResultBuilder() =
    member _.Bind(value: Result<'T, 'E>, next: 'T -> Result<'U, 'E>) : Result<'U, 'E> = Result.bind next value
    member _.Return(value: 'T) : Result<'T, 'E> = Ok value
    member _.ReturnFrom(value: Result<'T, 'E>) : Result<'T, 'E> = value

[<AutoOpen>]
module private ResultExpression =
    let result = ResultBuilder()

type private Reader(words: uint32[]) =
    let mutable position = 0

    member _.Position: int = position
    member _.Remaining: int = words.Length - position

    member this.Require(count: uint64) : Result<unit, BlockError> =
        if count <= uint64 this.Remaining then
            Ok()
        else
            Error(BlockError.Truncated(position, count, this.Remaining))

    member this.Next() : Result<uint32, BlockError> =
        result {
            do! this.Require 1UL
            let word = words[position]
            position <- position + 1
            return word
        }

    member this.Take(count: uint32) : Result<uint32[], BlockError> =
        result {
            do! this.Require(uint64 count)
            let taken = words[position .. position + int count - 1]
            position <- position + int count
            return taken
        }

module private Decode =

    let require (condition: bool) (error: BlockError) : Result<unit, BlockError> =
        if condition then Ok() else Error error

    /// Decodes `count` items in order and stops at the first fault.
    let collect (count: int) (item: int -> Result<'T, BlockError>) : Result<'T[], BlockError> =
        let decoded = Array.zeroCreate<'T> count
        let mutable index = 0
        let mutable fault = ValueNone

        while index < count && ValueOption.isNone fault do
            match item index with
            | Ok value -> decoded[index] <- value
            | Error error -> fault <- ValueSome error

            index <- index + 1

        match fault with
        | ValueSome error -> Error error
        | ValueNone -> Ok decoded

    let literal (maxVariable: uint32) (word: int) (encoded: uint32) : Result<Literal, BlockError> =
        let variable = encoded >>> 1

        if variable < 1u || variable > maxVariable then
            Error(BlockError.Literal(word, encoded, maxVariable))
        elif encoded &&& 1u = 0u then
            Ok(Positive(VarId variable))
        else
            Ok(Negative(VarId variable))

    let literals (maxVariable: uint32) (offset: int) (encoded: uint32[]) : Result<Literal[], BlockError> =
        collect encoded.Length (fun index -> literal maxVariable (offset + index) encoded[index])

    let initialClause (reader: Reader) (maxVariable: uint32) : Result<Literal[], BlockError> =
        result {
            let! count = reader.Next()
            let offset = reader.Position
            let! words = reader.Take count
            return! literals maxVariable offset words
        }

    let initialClauses (reader: Reader) (count: int) (maxVariable: uint32) : Result<Literal[][], BlockError> =
        collect count (fun _ -> initialClause reader maxVariable)

    let hint (encoded: uint32) : Hint =
        if encoded &&& KcertLrat.RatMarker = 0u then
            Rup(ClauseId encoded)
        else
            RatMarker(ClauseId(encoded ^^^ KcertLrat.RatMarker))

    let add (reader: Reader) (maxVariable: uint32) : Result<DerivationStep, BlockError> =
        result {
            let! id = reader.Next()
            let! literalCount = reader.Next()
            let! hintCount = reader.Next()
            do! reader.Require(uint64 literalCount + uint64 hintCount)
            let offset = reader.Position
            let! words = reader.Take literalCount
            let! literals = literals maxVariable offset words
            let! hints = reader.Take hintCount

            return
                Add
                    { ClauseId = ClauseId id
                      Literals = literals
                      Hints = Array.map hint hints }
        }

    let delete (reader: Reader) : Result<DerivationStep, BlockError> =
        result {
            let! count = reader.Next()
            let! ids = reader.Take count
            return Delete(Array.map ClauseId ids)
        }

    let step (reader: Reader) (maxVariable: uint32) : Result<DerivationStep, BlockError> =
        result {
            let offset = reader.Position
            let! operation = reader.Next()

            match operation with
            | KcertLrat.AddClauseOp -> return! add reader maxVariable
            | KcertLrat.DeleteClauseOp -> return! delete reader
            | _ -> return! Error(BlockError.UnknownOperation(offset, operation))
        }

    let steps (reader: Reader) (count: int) (maxVariable: uint32) : Result<DerivationStep[], BlockError> =
        collect count (fun _ -> step reader maxVariable)

/// Converts one raw Section 3 obligation block to the typed Wire representation.
module LratBlock =

    let decode (expected: global.Leana.Solvers.ObligationId) (words: uint32[]) : Result<Obligation, BlockError> =
        let (global.Leana.Solvers.ObligationId identifier) = expected
        let reader = Reader words

        result {
            let! actual = reader.Next()
            let! maxVariable = reader.Next()
            let! initialCount = reader.Next()
            let! stepCount = reader.Next()

            do! Decode.require (actual = identifier) (BlockError.ObligationId(identifier, actual))
            do!
                Decode.require
                    (maxVariable >= 1u && maxVariable <= uint32 KcertLrat.MaxVariableId)
                    (BlockError.MaxVariable(1, maxVariable))
            do!
                Decode.require
                    (uint64 initialCount <= uint64 words.Length && uint64 stepCount <= uint64 words.Length)
                    (BlockError.Truncated(reader.Position, uint64 initialCount + uint64 stepCount, reader.Remaining))

            let! initial = Decode.initialClauses reader (int initialCount) maxVariable
            let! steps = Decode.steps reader (int stepCount) maxVariable
            do! Decode.require (reader.Remaining = 0) (BlockError.LeftoverWords reader.Remaining)

            return
                { MaxVarId = maxVariable
                  InitialClauses = initial
                  Steps = steps }
        }
