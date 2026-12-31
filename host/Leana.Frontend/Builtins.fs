namespace Leana.Frontend

open Leana.LLIR

/// Operations written as function calls.
type internal Builtin =
    /// `shl x n`, `lshr x n`, `ashr x n`. Only the low 5 or 6 bits of the count matter
    /// (docs/LCTT.md section 7), unlike Lean's `<<<`, so shifts get names instead of that symbol.
    | Shift of BinaryOp
    /// `zext x`, to BitVec 64
    | Widen
    /// `trunc32 x`, from BitVec 64
    | Narrow of ScalarWidth
    /// `load_u32 region offset`, giving the value and the region
    | LoadFrom of ScalarWidth
    /// `store_u32 region offset value`, giving the region
    | StoreTo of ScalarWidth
    /// `split_at region length`, giving the low and the high part
    | SplitAt
    /// `join low high`
    | JoinParts

module internal Builtins =

    let private operations: Map<string, Builtin * int> =
        Map.ofList
            [ "shl", (Shift Shl, 2)
              "lshr", (Shift LShr, 2)
              "ashr", (Shift AShr, 2)
              "zext", (Widen, 1)
              "trunc8", (Narrow Bits8, 1)
              "trunc16", (Narrow Bits16, 1)
              "trunc32", (Narrow Bits32, 1)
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

    /// Comparisons without a symbol, valid only after `if`.
    let private comparisons: Map<string, Comparison> =
        Map.ofList [ "slt", SLt; "sle", SLe; "sgt", SGt; "sge", SGe ]

    /// The operation of that name and how many arguments it takes.
    let find (name: string) : (Builtin * int) voption =
        operations.TryFind name |> ValueOption.ofOption

    let findComparison (name: string) : Comparison voption =
        comparisons.TryFind name |> ValueOption.ofOption

    let isReserved (name: string) : bool = operations.ContainsKey name || comparisons.ContainsKey name
