namespace Leana.DiffFuzz

open Leana.LLIR
open Leana.LLIR.LittleEndian
open Leana.Frontend
open Leana.DiffFuzz.Interop

/// The dual-target smoke program of gate G1 (docs/L3-PBO.md section 2), from surface source.
///
/// Account data: `a`, `b`, `mixed`, `shifted`, 8 bytes each. For `b = 0` it returns status 1.
/// Otherwise it returns 0 after computing, with K a constant:
///
///     shifted = zext(neg32(trunc a)) >> 4
///     mixed   = ((a ^ K) / b) * shifted + (a ^ K) % b
module SmokeProgram =

    [<Literal>]
    let DivisorIsZero = 1UL

    [<Literal>]
    let Constant = 0x9E3779B97F4A7C15UL

    [<Literal>]
    let private ShiftCount = 4

    [<Literal>]
    let private DataBytes = 32

    let source: string =
        let regionBytes = SealevelInput.DataOffset + DataBytes

        $"
def scaled (a : BitVec 64) : BitVec 64 :=
  lshr (zext (-(trunc32 a))) {ShiftCount}

export def {EntryPoint.Symbol} (@1 input : LinearRegion {regionBytes} RW) : BitVec 64 × LinearRegion {regionBytes} RW :=
  let (header, data) := split_at input {SealevelInput.DataOffset};
  let (a, data) := load_u64 data 0;
  let (b, data) := load_u64 data 8;
  if b == 0 then
    ({DivisorIsZero}, join header data)
  else
    let shifted := scaled a;
    let masked := a ^^^ 0x{Constant:X};
    let mixed := masked / b * shifted + masked %% b;
    let data := store_u64 data 16 mixed;
    let data := store_u64 data 24 shifted;
    (0, join header data)
"

    /// The account content for one pair of operands, with both outputs zero.
    let account (first: uint64) (second: uint64) : byte array =
        Array.concat [ bytes64 first; bytes64 second; bytes64 0UL; bytes64 0UL ]

    /// What the account must hold afterwards, from the formula alone. Requires `second` not zero.
    let expected (first: uint64) (second: uint64) : byte array =
        let shifted = uint64 (0u - uint32 first) >>> ShiftCount
        let masked = first ^^^ Constant
        let mixed = masked / second * shifted + masked % second
        Array.concat [ bytes64 first; bytes64 second; bytes64 mixed; bytes64 shifted ]

    let compile () : Result<ValidatedModule, FrontendError> = Compiler.compile source
