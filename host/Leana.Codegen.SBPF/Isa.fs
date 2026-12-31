namespace Leana.Codegen.SBPF

open Leana.LLIR

type Register =
    | R0
    | R1
    | R2
    | R3
    | R4
    | R5
    | R6
    | R7
    | R8
    | R9
    /// The read-only frame pointer.
    | R10

/// One raw 64-bit instruction slot.
[<Struct>]
type Slot =
    { Opcode: byte
      Destination: byte
      Source: byte
      Offset: int16
      Immediate: int32 }

type AluOperation =
    | AluAdd
    | AluSub
    | AluMul
    | AluDiv
    | AluOr
    | AluAnd
    | AluLsh
    | AluRsh
    | AluMod
    | AluXor
    | AluMov
    | AluArsh

/// The sBPF v3 encodings Leana emits (docs/LSBPF.md section 2), and nothing else.
module Isa =

    [<Literal>]
    let SlotBytes = 8

    [<Literal>]
    let FramePointer = 10uy

    /// Marks an instruction whose second operand is a register.
    [<Literal>]
    let RegisterSource = 0x08uy

    [<Literal>]
    let ClassMask = 0x07uy

    [<Literal>]
    let OperationMask = 0xf0uy

    [<Literal>]
    let ClassLoad = 0x01uy

    [<Literal>]
    let ClassStoreImmediate = 0x02uy

    [<Literal>]
    let ClassStore = 0x03uy

    [<Literal>]
    let ClassAlu32 = 0x04uy

    [<Literal>]
    let ClassJump64 = 0x05uy

    [<Literal>]
    let ClassJump32 = 0x06uy

    [<Literal>]
    let ClassAlu64 = 0x07uy

    [<Literal>]
    let private MemoryMode = 0x60uy

    [<Literal>]
    let OperationNegate = 0x80uy

    [<Literal>]
    let OperationEndian = 0xd0uy

    [<Literal>]
    let LoadWide = 0x18uy

    [<Literal>]
    let JumpAlways = 0x05uy

    [<Literal>]
    let Call = 0x85uy

    [<Literal>]
    let Exit = 0x95uy

    /// `src` of a call to a syscall and of a call to a function in the same program.
    [<Literal>]
    let SyscallSource = 0uy

    [<Literal>]
    let FunctionSource = 1uy

    let number (register: Register) : byte =
        match register with
        | R0 -> 0uy
        | R1 -> 1uy
        | R2 -> 2uy
        | R3 -> 3uy
        | R4 -> 4uy
        | R5 -> 5uy
        | R6 -> 6uy
        | R7 -> 7uy
        | R8 -> 8uy
        | R9 -> 9uy
        | R10 -> FramePointer

    let allAluOperations: AluOperation list =
        [ AluAdd
          AluSub
          AluMul
          AluDiv
          AluOr
          AluAnd
          AluLsh
          AluRsh
          AluMod
          AluXor
          AluMov
          AluArsh ]

    let aluCode (operation: AluOperation) : byte =
        match operation with
        | AluAdd -> 0x00uy
        | AluSub -> 0x10uy
        | AluMul -> 0x20uy
        | AluDiv -> 0x30uy
        | AluOr -> 0x40uy
        | AluAnd -> 0x50uy
        | AluLsh -> 0x60uy
        | AluRsh -> 0x70uy
        | AluMod -> 0x90uy
        | AluXor -> 0xa0uy
        | AluMov -> 0xb0uy
        | AluArsh -> 0xc0uy

    let aluClass (width: AluWidth) : byte =
        match width with
        | Alu32 -> ClassAlu32
        | Alu64 -> ClassAlu64

    let allComparisons: Comparison list = [ Eq; Ne; ULt; ULe; UGt; UGe; SLt; SLe; SGt; SGe; BitTest ]

    let jumpCode (comparison: Comparison) : byte =
        match comparison with
        | Eq -> 0x10uy
        | UGt -> 0x20uy
        | UGe -> 0x30uy
        | BitTest -> 0x40uy
        | Ne -> 0x50uy
        | SGt -> 0x60uy
        | SGe -> 0x70uy
        | ULt -> 0xa0uy
        | ULe -> 0xb0uy
        | SLt -> 0xc0uy
        | SLe -> 0xd0uy

    let jumpClass (width: AluWidth) : byte =
        match width with
        | Alu32 -> ClassJump32
        | Alu64 -> ClassJump64

    let allWidths: ScalarWidth list = [ Bits8; Bits16; Bits32; Bits64 ]

    let private sizeCode (width: ScalarWidth) : byte =
        match width with
        | Bits32 -> 0x00uy
        | Bits16 -> 0x08uy
        | Bits8 -> 0x10uy
        | Bits64 -> 0x18uy

    let memoryOpcode (memoryClass: byte) (width: ScalarWidth) : byte =
        memoryClass ||| MemoryMode ||| sizeCode width

    let encode (slot: Slot) : uint64 =
        uint64 slot.Opcode
        ||| (uint64 slot.Destination <<< 8)
        ||| (uint64 slot.Source <<< 12)
        ||| (uint64 (uint16 slot.Offset) <<< 16)
        ||| (uint64 (uint32 slot.Immediate) <<< 32)

    let decode (word: uint64) : Slot =
        { Opcode = byte word
          Destination = byte (word >>> 8) &&& 0x0fuy
          Source = byte (word >>> 12) &&& 0x0fuy
          Offset = int16 (uint16 (word >>> 16))
          Immediate = int32 (uint32 (word >>> 32)) }

    /// True when sign-extending a 32-bit immediate gives back this 64-bit value.
    let fitsImmediate (value: uint64) : bool = uint64 (int64 (int32 value)) = value
