namespace Leana.Codegen.X64

open Leana.LLIR

type Register =
    | Rax
    | Rcx
    | Rdx
    | Rbx
    | Rsp
    | Rbp
    | Rsi
    | Rdi
    | R8
    | R9
    | R10
    | R11
    | R12
    | R13
    | R14
    | R15

type ArithmeticOperation =
    | IntAdd
    | IntOr
    | IntAnd
    | IntSub
    | IntXor
    | IntCompare
    /// `and` that keeps only the flags.
    | IntTest

type ShiftOperation =
    | ShiftLeft
    | ShiftRight
    | ShiftRightSigned

type UnaryOperation =
    | IntNot
    | IntNegate
    /// Divides rdx:rax by the register, leaving the quotient in rax and the remainder in rdx.
    | IntDivide

type BranchCondition =
    | Equal
    | NotEqual
    | Below
    | BelowOrEqual
    | Above
    | AboveOrEqual
    | Less
    | LessOrEqual
    | Greater
    | GreaterOrEqual

type RegisterOrImmediate =
    | Reg of Register
    /// Sign-extended to 64 bits by 64-bit instructions.
    | Imm of int32

/// A place inside one function.
type Label =
    | BlockStart of BlockId
    /// Code that prepares the taken edge of a block's conditional branch.
    | TakenEdge of BlockId
    /// The inline loop of the bulk operation that returns this CuToken.
    | BulkLoop of ValueId
    | BulkEnd of ValueId
    | Epilogue
    // The points where the unwinding rules change.
    | CallerFrameSaved
    | FrameAnchored
    | RegistersSaved
    | FrameReleased

/// What an item contributes besides its bytes.
type AsmRole =
    | LabelMark of Label
    | ExternCall
    | PlainInstruction

/// Every instruction this backend can emit. The type is the whitelist: indirect jumps, vector
/// instructions and system calls have no case here.
type Asm =
    | MoveRegister of AluWidth * destination: Register * source: Register
    | MoveConstant of Register * uint64
    | Arithmetic of ArithmeticOperation * AluWidth * destination: Register * RegisterOrImmediate
    | Multiply of AluWidth * destination: Register * RegisterOrImmediate
    | UnaryArithmetic of UnaryOperation * AluWidth * Register
    | ShiftConstant of ShiftOperation * AluWidth * Register * count: byte
    /// The count is in cl.
    | ShiftVariable of ShiftOperation * AluWidth * Register
    | SwapBytes of SwapWidth * Register
    /// Zero-extends to 64 bits.
    | Load of ScalarWidth * destination: Register * address: Register * displacement: int32
    | Store of ScalarWidth * address: Register * displacement: int32 * source: Register
    | LoadRodataAddress of Register * RodataId * start: uint32
    | Jump of Label
    | JumpIf of BranchCondition * Label
    | CallFunction of FunctionId
    | CallExtern of symbol: string
    | PushFramePointer
    | PopFramePointer
    | ReturnToCaller
    /// `ud2`, only for `trap_abort`.
    | Trap
    /// Emits nothing.
    | Mark of Label

module Isa =

    let roleOf (item: Asm) : AsmRole =
        match item with
        | Mark label -> LabelMark label
        | CallExtern _ -> ExternCall
        | MoveRegister _
        | MoveConstant _
        | Arithmetic _
        | Multiply _
        | UnaryArithmetic _
        | ShiftConstant _
        | ShiftVariable _
        | SwapBytes _
        | Load _
        | Store _
        | LoadRodataAddress _
        | Jump _
        | JumpIf _
        | CallFunction _
        | PushFramePointer
        | PopFramePointer
        | ReturnToCaller
        | Trap -> PlainInstruction

    /// The register's number in instruction encodings.
    let number (register: Register) : byte =
        match register with
        | Rax -> 0uy
        | Rcx -> 1uy
        | Rdx -> 2uy
        | Rbx -> 3uy
        | Rsp -> 4uy
        | Rbp -> 5uy
        | Rsi -> 6uy
        | Rdi -> 7uy
        | R8 -> 8uy
        | R9 -> 9uy
        | R10 -> 10uy
        | R11 -> 11uy
        | R12 -> 12uy
        | R13 -> 13uy
        | R14 -> 14uy
        | R15 -> 15uy

    /// The register's number in DWARF unwind tables, which orders the first eight differently.
    let dwarfNumber (register: Register) : byte =
        match register with
        | Rdx -> 1uy
        | Rcx -> 2uy
        | Rsi -> 4uy
        | Rdi -> 5uy
        | Rbp -> 6uy
        | Rsp -> 7uy
        | Rax
        | Rbx
        | R8
        | R9
        | R10
        | R11
        | R12
        | R13
        | R14
        | R15 -> number register

    /// Registers a C caller expects back unchanged, apart from rbp and rsp.
    let calleeSaved: Register list = [ Rbx; R12; R13; R14; R15 ]

    let arguments: Register list = [ Rdi; Rsi; Rdx; Rcx; R8; R9 ]
