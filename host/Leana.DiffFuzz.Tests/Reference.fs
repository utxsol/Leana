/// What LLIR's scalar operations mean (docs/LLIR.md section 4), written with .NET integers only.
/// From LLIR it takes the names of the operations and nothing that computes with them.
module Leana.DiffFuzz.Tests.Reference

open System
open Leana.LLIR

/// The edge values of docs/LSEC-QA.md section 5.
let edges: uint64 list =
    [ 0UL
      1UL
      0x7FFFFFFFUL
      0x80000000UL
      0xFFFFFFFFUL
      0x7FFFFFFFFFFFFFFFUL
      0x8000000000000000UL
      0xFFFFFFFFFFFFFFFFUL ]

let shiftCounts: uint64 list = [ 0UL; 1UL; 31UL; 32UL; 63UL; 64UL; 65UL; 255UL ]

[<Literal>]
let private Seed = 20261231

/// The same values on every run.
let private wordsFrom (seed: int) (count: int) : uint64 list =
    let random = Random seed
    List.init count (fun _ -> uint64 (random.NextInt64(Int64.MinValue, Int64.MaxValue)))

let randomWords (count: int) : uint64 list = wordsFrom Seed count

/// A stream of its own for each of a family of programs, so that they do not repeat one another's
/// inputs.
let randomWordsFor (program: int) (count: int) : uint64 list = wordsFrom (Seed + program) count

let edgePairs: (uint64 * uint64) list =
    List.allPairs edges edges @ List.pairwise (randomWords 33)

/// The low bits a `bv32` or `bv64` keeps.
let truncated (width: AluWidth) (value: uint64) : uint64 =
    match width with
    | Alu32 -> uint64 (uint32 value)
    | Alu64 -> value

let private shiftRightSigned width (value: uint64) (count: int) : uint64 =
    match width with
    | Alu32 -> uint64 (uint32 (int32 (uint32 value) >>> count))
    | Alu64 -> uint64 (int64 value >>> count)

let binary (width: AluWidth) (operator: BinaryOp) (left: uint64) (right: uint64) : uint64 =
    let left, right = truncated width left, truncated width right

    let count =
        match width with
        | Alu32 -> int (right % 32UL)
        | Alu64 -> int (right % 64UL)

    match operator with
    | Add -> left + right
    | Sub -> left - right
    | Mul -> left * right
    | And -> left &&& right
    | Or -> left ||| right
    | Xor -> left ^^^ right
    | Shl -> left <<< count
    | LShr -> left >>> count
    | AShr -> shiftRightSigned width left count
    | UDivNz -> left / right
    | URemNz -> left % right
    |> truncated width

let unary (width: AluWidth) (operator: UnaryOp) (value: uint64) : uint64 =
    match operator with
    | Neg -> 0UL - value
    | Not -> ~~~value
    |> truncated width

let holds (width: AluWidth) (comparison: Comparison) (left: uint64) (right: uint64) : bool =
    let left, right = truncated width left, truncated width right

    let signed value =
        match width with
        | Alu32 -> int64 (int32 (uint32 value))
        | Alu64 -> int64 value

    match comparison with
    | Eq -> left = right
    | Ne -> left <> right
    | ULt -> left < right
    | ULe -> left <= right
    | UGt -> left > right
    | UGe -> left >= right
    | SLt -> signed left < signed right
    | SLe -> signed left <= signed right
    | SGt -> signed left > signed right
    | SGe -> signed left >= signed right
    | BitTest -> left &&& right <> 0UL
