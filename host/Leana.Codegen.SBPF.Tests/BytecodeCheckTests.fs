/// Hand-made bytecode with one banned feature each.
module Leana.Codegen.SBPF.Tests.BytecodeCheckTests

open Leana.LLIR
open Leana.Codegen.SBPF
open Xunit

let private slot opcode destination source offset immediate : Slot =
    { Opcode = opcode
      Destination = destination
      Source = source
      Offset = offset
      Immediate = immediate }

let private exit: Slot = slot Isa.Exit 0uy 0uy 0s 0

let private textOf (slots: Slot list) : AssembledText =
    { Slots = Array.ofList slots
      Loops = []
      Syscalls = []
      Functions = Map.ofList [ FunctionId 0, 0 ] }

/// Gives every function the largest frame, for tests that are not about frames.
let private check (text: AssembledText) : Result<unit, SbpfError> =
    BytecodeCheck.check (text.Functions |> Map.map (fun _ _ -> Limits.MaxFrameBytes)) text

let private rejectsAt pc fault (slots: Slot list) =
    match check (textOf slots) with
    | Error error -> Assert.Equal(IllegalBytecode(pc, fault), error)
    | Ok() -> Assert.Fail $"expected {fault}"

let private accepts (slots: Slot list) =
    match check (textOf slots) with
    | Ok() -> ()
    | Error error -> Assert.Fail $"{error}"

[<Fact>]
let ``callx is refused`` () =
    rejectsAt 0 (IllegalOpcode 0x8Duy) [ slot 0x8Duy 1uy 0uy 0s 0; exit ]

[<Theory>]
[<InlineData(0x86uy)>] // lmul32 imm
[<InlineData(0x8Euy)>] // lmul32 reg
[<InlineData(0x96uy)>] // lmul64 imm
[<InlineData(0x9Euy)>] // lmul64 reg
[<InlineData(0xF6uy)>] // srem64 imm
[<InlineData(0xE6uy)>] // srem32 imm
[<InlineData(0xEEuy)>] // srem32 reg
[<InlineData(0xF7uy)>] // hor64 imm
let ``v2-only opcodes are refused`` (opcode: byte) =
    rejectsAt 0 (IllegalOpcode opcode) [ slot opcode 1uy 0uy 0s 1; exit ]

[<Fact>]
let ``v2 udiv32 and sdiv32 share their bytes with v3 32-bit jumps`` () =
    // SIMD-0377 reused the PQR class, so these bytes cannot be told apart by opcode. As v3 code
    // they are jset32 and jslt32, and are judged as such.
    Assert.Equal(0x46uy, Isa.jumpClass Alu32 ||| Isa.jumpCode BitTest)
    Assert.Equal(0xC6uy, Isa.jumpClass Alu32 ||| Isa.jumpCode SLt)
    accepts [ slot 0x46uy 1uy 0uy 0s 1; exit ]

[<Theory>]
[<InlineData(0xB7uy)>] // mov64 imm
[<InlineData(0x07uy)>] // add64 imm, which v1 and v2 allowed
[<InlineData(0x04uy)>] // add32 imm
let ``writing r10 is refused`` (opcode: byte) =
    rejectsAt 0 WriteToFramePointer [ slot opcode Isa.FramePointer 0uy 0s 64; exit ]

[<Fact>]
let ``loading into r10 is refused and storing through it is not`` () =
    let load = Isa.memoryOpcode Isa.ClassLoad Bits64
    let store = Isa.memoryOpcode Isa.ClassStore Bits64
    rejectsAt 0 WriteToFramePointer [ slot load Isa.FramePointer 1uy 0s 0; exit ]
    accepts [ slot store Isa.FramePointer 1uy -8s 0; exit ]

[<Theory>]
[<InlineData(0x67uy, 64)>]
[<InlineData(0x77uy, 64)>]
[<InlineData(0xC7uy, 64)>]
[<InlineData(0x64uy, 32)>]
[<InlineData(0x74uy, 32)>]
[<InlineData(0xC4uy, 32)>]
let ``an immediate shift must stay below the width`` (opcode: byte, width: int) =
    accepts [ slot opcode 1uy 0uy 0s (width - 1); exit ]
    rejectsAt 0 (ShiftOutOfRange width) [ slot opcode 1uy 0uy 0s width; exit ]
    rejectsAt 0 (ShiftOutOfRange -1) [ slot opcode 1uy 0uy 0s -1; exit ]

[<Theory>]
[<InlineData(0x37uy)>]
[<InlineData(0x34uy)>]
[<InlineData(0x97uy)>]
[<InlineData(0x94uy)>]
let ``dividing by a zero immediate is refused`` (opcode: byte) =
    rejectsAt 0 DivisionByZeroImmediate [ slot opcode 1uy 0uy 0s 0; exit ]

[<Fact>]
let ``backward jumps need a matching loop annotation`` () =
    let slots = [ slot 0xB7uy 1uy 0uy 0s 0; slot Isa.JumpAlways 0uy 0uy -2s 0 ]
    rejectsAt 1 (UnannotatedBackwardJump 0) slots

    let annotated header =
        { textOf slots with
            Loops = [ { BackEdgePc = 1; HeaderPc = header; MaxTrips = 1u } ] }

    Assert.Equal(Ok(), check (annotated 0))
    Assert.Equal(Error(IllegalBytecode(1, UnannotatedBackwardJump 0)), check (annotated 1))

[<Fact>]
let ``jumps stay in text and never land inside lddw`` () =
    let wide = [ slot Isa.LoadWide 1uy 0uy 0s 1; slot 0uy 0uy 0uy 0s 0 ]
    rejectsAt 0 (JumpOutOfText 9) [ slot Isa.JumpAlways 0uy 0uy 8s 0; exit ]
    rejectsAt 0 (JumpOutOfText -1) [ slot Isa.JumpAlways 0uy 0uy -2s 0; exit ]
    rejectsAt 0 (JumpIntoWideLoad 2) (slot Isa.JumpAlways 0uy 0uy 1s 0 :: wide @ [ exit ])
    rejectsAt 0 (JumpIntoWideLoad 2) (slot Isa.Call 0uy 1uy 0s 1 :: wide @ [ exit ])

[<Fact>]
let ``lddw needs a clean second half`` () =
    rejectsAt 0 IncompleteWideLoad [ slot Isa.LoadWide 1uy 0uy 0s 1 ]
    rejectsAt 0 IncompleteWideLoad [ slot Isa.LoadWide 1uy 0uy 0s 1; slot 0uy 1uy 0uy 0s 0; exit ]

[<Fact>]
let ``unknown syscalls and unused fields are refused`` () =
    rejectsAt 0 (UnknownSyscallHash 7u) [ slot Isa.Call 0uy 0uy 0s 7; exit ]
    rejectsAt 0 NonZeroUnusedField [ slot 0x0Fuy 1uy 2uy 0s 5; exit ]
    rejectsAt 0 (InvalidSwapWidth 8) [ slot 0xDCuy 1uy 0uy 0s 8; exit ]
    rejectsAt 0 (InvalidRegister 11uy) [ slot 0x0Fuy 1uy 11uy 0s 0; exit ]

/// Two functions, the second starting at slot `second`.
let private rejectsPair second pc fault (slots: Slot list) =
    let text =
        { textOf slots with
            Functions = Map.ofList [ FunctionId 0, 0; FunctionId 1, second ] }

    Assert.Equal(Error(IllegalBytecode(pc, fault)), check text)

let private move: Slot = slot 0xB7uy 0uy 0uy 0s 0

[<Fact>]
let ``a call must land on a function entry`` () =
    rejectsPair 2 0 (CallNotToFunction 3) [ slot Isa.Call 0uy 1uy 0s 2; exit; move; exit ]

[<Fact>]
let ``a jump may not leave its function`` () =
    rejectsPair 2 0 (JumpLeavesFunction 2) [ slot Isa.JumpAlways 0uy 0uy 1s 0; exit; exit ]

[<Fact>]
let ``a function may not run on into the next`` () =
    rejectsPair 1 0 FallsOffTheEnd [ move; exit ]

[<Theory>]
[<InlineData(0s)>]
[<InlineData(8s)>]
[<InlineData(-4s)>]
[<InlineData(-4104s)>]
let ``a stack access stays inside the frame`` (offset: int16) =
    let load = Isa.memoryOpcode Isa.ClassLoad Bits64
    let store = Isa.memoryOpcode Isa.ClassStore Bits64
    let fault = StackAccessOutOfFrame(int offset)
    rejectsAt 0 fault [ slot load 1uy Isa.FramePointer offset 0; exit ]
    rejectsAt 0 fault [ slot store Isa.FramePointer 1uy offset 0; exit ]

[<Fact>]
let ``the whole of a frame can be addressed`` () =
    let store = Isa.memoryOpcode Isa.ClassStore Bits8
    accepts [ slot store Isa.FramePointer 1uy -1s 0; slot store Isa.FramePointer 1uy -4096s 0; exit ]

[<Fact>]
let ``code may not run off its end`` () =
    rejectsAt 0 FallsOffTheEnd [ slot 0xB7uy 0uy 0uy 0s 0 ]

[<Theory>]
[<InlineData(16, 48)>]
[<InlineData(48, 16)>]
let ``each function is held to its own frame`` (firstFrame: int, secondFrame: int) =
    let store = Isa.memoryOpcode Isa.ClassStore Bits8
    let frames = Map.ofList [ FunctionId 0, uint32 firstFrame; FunctionId 1, uint32 secondFrame ]
    let touch offset = slot store Isa.FramePointer 1uy (int16 offset) 0

    let check first second =
        { textOf [ touch first; exit; touch second; exit ] with
            Functions = Map.ofList [ FunctionId 0, 0; FunctionId 1, 2 ] }
        |> BytecodeCheck.check frames

    let outside pc offset : Result<unit, SbpfError> = Error(IllegalBytecode(pc, StackAccessOutOfFrame offset))
    // One byte inside the lower bound, at it, and past it.
    Assert.Equal(Ok(), check (1 - firstFrame) (1 - secondFrame))
    Assert.Equal(Ok(), check -firstFrame -secondFrame)
    Assert.Equal(outside 0 (-firstFrame - 1), check (-firstFrame - 1) -secondFrame)
    Assert.Equal(outside 2 (-secondFrame - 1), check -firstFrame (-secondFrame - 1))
    // The same for the top of the frame.
    Assert.Equal(outside 0 0, check 0 -1)
    Assert.Equal(outside 2 0, check -1 0)

[<Fact>]
let ``a frame of no bytes allows no stack access`` () =
    let text = textOf [ slot (Isa.memoryOpcode Isa.ClassStore Bits8) Isa.FramePointer 1uy -1s 0; exit ]
    let expected: Result<unit, SbpfError> = Error(IllegalBytecode(0, StackAccessOutOfFrame -1))
    Assert.Equal(expected, BytecodeCheck.check (Map.ofList [ FunctionId 0, 0u ]) text)
