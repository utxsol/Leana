namespace Leana.Frontend

open Leana.LLIR

/// Operations written as function calls.
///
/// Shift counts are taken modulo the width, as LLIR and both targets define them. That is why shifts
/// have names here instead of Lean's `<<<`, which gives zero for a count at or above the width.
type internal Builtin =
    /// `shl x n`, `lshr x n`, `ashr x n`
    | Shift of BinaryOp
    /// `zext x`, to BitVec 64
    | Widen
    /// `trunc32 x`, from BitVec 64
    | Narrow of ScalarWidth
    /// `bswap32 x`
    | SwapEndian of SwapWidth
    /// `load_u32 region offset`, giving the value and the region
    | LoadFrom of ScalarWidth
    /// `store_u32 region offset value`, giving the region
    | StoreTo of ScalarWidth
    /// `split_at region length`, giving the low and the high part
    | SplitAt
    /// `join low high`
    | JoinParts

module internal Builtins =

    let private table: Map<string, Builtin * int> =
        Map.ofList
            [ "shl", (Shift Shl, 2)
              "lshr", (Shift LShr, 2)
              "ashr", (Shift AShr, 2)
              "zext", (Widen, 1)
              "trunc8", (Narrow Bits8, 1)
              "trunc16", (Narrow Bits16, 1)
              "trunc32", (Narrow Bits32, 1)
              "bswap16", (SwapEndian Swap16, 1)
              "bswap32", (SwapEndian Swap32, 1)
              "bswap64", (SwapEndian Swap64, 1)
              "load_u8", (LoadFrom Bits8, 2)
              "load_u16", (LoadFrom Bits16, 2)
              "load_u32", (LoadFrom Bits32, 2)
              "load_u64", (LoadFrom Bits64, 2)
              "store_u8", (StoreTo Bits8, 3)
              "store_u16", (StoreTo Bits16, 3)
              "store_u32", (StoreTo Bits32, 3)
              "store_u64", (StoreTo Bits64, 3)
              "split_at", (SplitAt, 2)
              "join", (JoinParts, 2) ]

    /// The operation of that name and how many arguments it takes.
    let find (name: string) : (Builtin * int) voption =
        match table.TryFind name with
        | Some found -> ValueSome found
        | None -> ValueNone

    /// Also covers the comparison names that are only valid after `if`.
    let isReserved (name: string) : bool =
        table.ContainsKey name || List.contains name [ "slt"; "sle"; "sgt"; "sge"; "bit_test" ]
