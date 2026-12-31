/// The smoke computation with its constant in `.rodata`, which surface source cannot express yet.
/// It compiles to two segments.
module Leana.DiffFuzz.Tests.RodataProgram

open Leana.LLIR
open Leana.LLIR.LittleEndian
open Leana.DiffFuzz
open Leana.DiffFuzz.Interop

[<Literal>]
let private ShiftCount = 4

[<Literal>]
let private DataBytes = 32u

[<Literal>]
let private WordAlign = 8u

let private input =
    Region
        { Length = uint32 SealevelInput.DataOffset + DataBytes
          Align = WordAlign
          Permission = ReadWrite
          Window = ValueNone }

let private constants: RodataSymbol =
    { Id = RodataId 0
      Name = "smoke_constant"
      Offset = Profile.NullGuardBytes
      Align = WordAlign
      Bytes = List.ofArray (bytes64 SmokeProgram.Constant) }

// Value names. Every access renames its region, so regions carry a number.
let private whole, header0, data0, a, data1, b, data2, joined0 =
    ValueId 0, ValueId 1, ValueId 2, ValueId 3, ValueId 4, ValueId 5, ValueId 6, ValueId 7

let private cu0, cuZero, cuMain = ValueId 8, ValueId 9, ValueId 10
let private inputZero, inputMain = ValueId 11, ValueId 12
let private header1, data3, data4, data5, joined1 = ValueId 13, ValueId 14, ValueId 15, ValueId 16, ValueId 17
let private narrow, negated, widened, shifted = ValueId 18, ValueId 19, ValueId 20, ValueId 21
let private view, constant, viewAfter, masked = ValueId 22, ValueId 23, ValueId 24, ValueId 25
let private quotient, remainder, scaled, mixed = ValueId 26, ValueId 27, ValueId 28, ValueId 29

let private load result regionOut region (offset: uint64) : Instruction =
    RegionLoad
        { Result = result
          RegionOut = regionOut
          Region = region
          Offset = Literal offset
          Width = Bits64 }

let private store regionOut region (offset: uint64) source : Instruction =
    RegionStore
        { RegionOut = regionOut
          Region = region
          Offset = Literal offset
          Width = Bits64
          Source = Value source }

/// Separates the account's data from the serialized header in front of it.
let private split headerPart data region : Instruction =
    RegionSplit
        { Low = headerPart
          High = data
          Region = region
          At = uint32 SealevelInput.DataOffset }

let private join joined low high : Instruction =
    RegionJoin
        { Joined = joined
          Low = low
          High = high }

/// The CU charge of a block is filled in by `Planner.plan`.
let private block id parameters instructions terminator : Block =
    { Id = BlockId id
      Parameters = parameters |> List.map (fun (value, valueType) -> { Id = value; Type = valueType })
      CuCharge = 0UL
      Instructions = instructions
      Terminator = terminator }

let private readOperands: Block =
    let next target : Edge =
        { Target = BlockId target
          Arguments = [ Value joined0; Value cu0 ] }

    let divisorIsSet =
        { Width = Alu64
          Comparison = Ne
          Left = Value b
          Right = Literal 0UL }

    block
        0
        [ whole, input; cu0, CuToken ]
        [ split header0 data0 whole
          load a data1 data0 0UL
          load b data2 data1 8UL
          join joined0 header0 data2 ]
        (BranchIf(divisorIsSet, next 2, next 1))

let private refuseZero: Block =
    block 1 [ inputZero, input; cuZero, CuToken ] [] (Return([ Literal SmokeProgram.DivisorIsZero; Value inputZero ], cuZero))

let private compute: Block =
    let binary result operator left right =
        Binary(result, Alu64, operator, Value left, right)

    let constantView: RodataOperation =
        { Region = view
          Symbol = constants.Id
          Start = 0u
          Length = uint32 constants.Bytes.Length }

    block
        2
        [ inputMain, input; cuMain, CuToken ]
        [ Truncate(narrow, Bits32, a)
          Unary(negated, Alu32, Neg, Value narrow)
          ZeroExtend(widened, negated)
          binary shifted LShr widened (Literal(uint64 ShiftCount))
          RegionFromRodata constantView
          load constant viewAfter view 0UL
          RodataRelease viewAfter
          binary masked Xor a (Value constant)
          binary quotient UDivNz masked (Value b)
          binary remainder URemNz masked (Value b)
          binary scaled Mul quotient (Value shifted)
          binary mixed Add scaled (Value remainder)
          split header1 data3 inputMain
          store data4 data3 16UL mixed
          store data5 data4 24UL shifted
          join joined1 header1 data5 ]
        (Return([ Literal 0UL; Value joined1 ], cuMain))

let source: Module =
    { Name = "smoke_rodata"
      Profile = PortableDual
      Rodata = [ constants ]
      ExternSymbols = []
      Functions =
        [ { Id = FunctionId 0
            Name = EntryPoint.Symbol
            Visibility = ExportedEntrypoint
            Parameters = [ input ]
            Returns = Pair(Scalar Bits64, input)
            Frame = Planner.frameOf []
            Claims = Planner.unplanned
            Blocks = [ readOperands; refuseZero; compute ] } ] }
