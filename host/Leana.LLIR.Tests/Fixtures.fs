module Leana.LLIR.Tests.Fixtures

open Leana.LLIR
open Xunit

let v (number: int) : ValueId = ValueId number
let bb (number: int) : BlockId = BlockId number
let use' (number: int) : Operand = Value(v number)
let lit (value: uint64) : Operand = Literal value

let bv64: ValueType = Scalar Bits64
let bv32: ValueType = Scalar Bits32

let regionOf (length: uint32) (align: uint32) (permission: Permission) : RegionType =
    { Length = length
      Align = align
      Permission = permission
      Window = ValueNone }

let rw64: ValueType = Region(regionOf 64u 8u ReadWrite)
let ro64: ValueType = Region(regionOf 64u 8u ReadOnly)

let param (number: int) (valueType: ValueType) : Parameter = { Id = v number; Type = valueType }

let block (number: int) parameters instructions terminator : Block =
    { Id = bb number
      Parameters = parameters
      CuCharge = 1000UL
      Instructions = instructions
      Terminator = terminator }

let goto (target: int) (arguments: Operand list) : Edge =
    { Target = bb target
      Arguments = arguments }

let when64 comparison left right : Condition =
    { Width = Alu64
      Comparison = comparison
      Left = left
      Right = right }

let claims: ResourceClaims =
    { MaxCu = 100_000UL
      MaxCallDepth = 4u
      MaxCumulativeStack = 4096u
      SyscallMask = 0UL }

let emptyFrame: FrameDescriptor =
    { Slots = []
      SpillBytes = 0u
      FrameBytes = 0u }

let func (id: int) parameters returns blocks : Function =
    { Id = FunctionId id
      Name = $"f{id}"
      Visibility = ExportedEntrypoint
      Parameters = parameters
      Returns = returns
      Frame = emptyFrame
      Claims = claims
      Blocks = blocks }

let moduleOf (functions: Function list) : Module =
    { Name = "fixture"
      Profile = PortableDual
      Rodata = []
      ExternSymbols = []
      Functions = functions }

/// The number of the CuToken every single-block fixture receives.
[<Literal>]
let Cu = 90

/// A function with one block that takes `types` as values 0, 1, ... and the CuToken as value 90.
let straight (types: ValueType list) returns instructions terminator : Function =
    let parameters = types |> List.mapi param
    func 0 types returns [ block 0 (parameters @ [ param Cu CuToken ]) instructions terminator ]

let ret (values: Operand list) : Terminator = Return(values, v Cu)

let cuFrom (taken: int) (returned: int) : CuThread =
    { Taken = v taken
      Returned = v returned }

let load64 result regionOut region offset : Instruction =
    RegionLoad
        { Result = v result
          RegionOut = v regionOut
          Region = v region
          Offset = offset
          Width = Bits64 }

let store64 regionOut region offset source : Instruction =
    RegionStore
        { RegionOut = v regionOut
          Region = v region
          Offset = offset
          Width = Bits64
          Source = source }

let split low high region at : Instruction =
    RegionSplit
        { Low = v low
          High = v high
          Region = v region
          At = at }

let join joined low high : Instruction =
    RegionJoin
        { Joined = v joined
          Low = v low
          High = v high }

let slot id size align : StackSlot =
    { Id = SlotId id
      Size = size
      Align = align }

let withSlots (slots: StackSlot list) (target: Function) : Function =
    { target with
        Frame =
            { Slots = slots
              SpillBytes = 0u
              FrameBytes = uint32 (FrameLayout.frameBytes slots 0u) } }

let accepts (llir: Module) : unit =
    match Validator.validate llir with
    | Ok _ -> ()
    | Error error -> Assert.Fail $"expected acceptance, got {error}"

/// Requires exactly this violation, so a module rejected for another reason fails the test.
let rejects (expected: Violation) (llir: Module) : unit =
    match Validator.validate llir with
    | Ok _ -> Assert.Fail $"expected {expected}, but the module was accepted"
    | Error error -> Assert.Equal(expected, error.Violation)

let rejectsFunction (expected: Violation) (target: Function) : unit = rejects expected (moduleOf [ target ])
let acceptsFunction (target: Function) : unit = accepts (moduleOf [ target ])

/// `counter = start; do { counter += step } while (counter <u limit)` with a separate latch block.
let countedLoop (maxTrips: uint32) (start: uint64) (step: uint64) (limit: uint64) : Function =
    let latch =
        BranchLoopBack
            { MaxTrips = maxTrips
              Condition = when64 ULt (use' 3) (lit limit)
              Header = goto 1 [ use' 3; use' 5 ]
              Exit = goto 3 [ use' 5 ] }

    func
        0
        [ bv64 ]
        (Single bv64)
        [ block 0 [ param 0 bv64; param 1 CuToken ] [] (Branch(goto 1 [ lit start; use' 1 ]))
          block 1 [ param 2 bv64; param 4 CuToken ] [] (Branch(goto 2 [ use' 4 ]))
          block 2 [ param 5 CuToken ] [ Binary(v 3, Alu64, Add, use' 2, lit step) ] latch
          block 3 [ param 6 CuToken ] [] (Return([ use' 3 ], v 6)) ]
