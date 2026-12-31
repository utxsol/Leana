namespace Leana.Codegen.X64

open Leana.LLIR

/// What a 32-bit PC-relative field must be pointed at.
type FixupTarget =
    | ToLabel of Label
    | ToFunction of FunctionId
    | ToExtern of string
    | ToRodata of RodataId * start: uint32

/// The bytes of one instruction. A fixup always covers the last four, so the field is relative to
/// the address right after it, which is the next instruction.
type EncodedInstruction =
    { Bytes: byte array
      Fixup: FixupTarget voption }

/// Intel's byte encodings, written from the instruction set reference.
///
/// Memory operands always use the 32-bit displacement form, as docs/LX64-ABI.md section 2 asks.
module Encoder =

    [<Literal>]
    let private OperandSizePrefix = 0x66uy

    [<Literal>]
    let private RexBase = 0x40uy

    /// Rex prefix bits, from the lowest.
    [<Literal>]
    let private RexB = 0x01uy

    [<Literal>]
    let private RexR = 0x04uy

    [<Literal>]
    let private RexW = 0x08uy

    /// Register numbers 8 to 15 put their top bit in the Rex prefix.
    [<Literal>]
    let private LowBits = 0x07uy

    [<Literal>]
    let private ModRegister = 0xC0uy

    [<Literal>]
    let private ModDisplacement32 = 0x80uy

    /// With mode 0, means `[rip + disp32]`.
    [<Literal>]
    let private RmRipRelative = 0x05uy

    /// A base whose low bits are 4 (rsp, r12) needs this index-free SIB byte.
    [<Literal>]
    let private SibNoIndex = 0x24uy

    [<Literal>]
    let private RmNeedsSib = 0x04uy

    /// The operand being addressed by the `rm` field.
    type private Rm =
        | Direct of Register
        | Memory of address: Register * displacement: int32

    type private Form =
        { Prefix: byte list
          Width: AluWidth
          Opcode: byte list
          /// A register number or an opcode extension.
          RegField: byte
          /// Byte registers 4 to 7 mean spl..dil only when a Rex prefix is present.
          ForceRex: bool
          Rm: Rm }

    let private low (number: byte) : byte = number &&& LowBits
    let private isHigh (number: byte) : bool = number > LowBits
    let private bit (condition: bool) (mask: byte) : byte = if condition then mask else 0uy
    let private wide (width: AluWidth) : byte = bit (width = Alu64) RexW
    let private immediate (value: int32) : byte array = LittleEndian.bytes32 (uint32 value)

    let private rmRegister (rm: Rm) : Register =
        match rm with
        | Direct register
        | Memory(register, _) -> register

    let private rex (bits: byte) (forced: bool) : byte list =
        if bits <> 0uy || forced then [ RexBase ||| bits ] else []

    let private operandBytes (regField: byte) (rm: Rm) : byte array =
        let reg = low regField <<< 3

        match rm with
        | Direct register -> [| ModRegister ||| reg ||| low (Isa.number register) |]
        | Memory(address, displacement) ->
            let baseBits = low (Isa.number address)
            let sib = if baseBits = RmNeedsSib then [| SibNoIndex |] else [||]
            Array.concat [ [| ModDisplacement32 ||| reg ||| baseBits |]; sib; immediate displacement ]

    let private encodeForm (form: Form) : byte array =
        let bits =
            wide form.Width
            ||| bit (isHigh form.RegField) RexR
            ||| bit (isHigh (Isa.number (rmRegister form.Rm))) RexB

        let lead = form.Prefix @ rex bits form.ForceRex @ form.Opcode
        Array.append (Array.ofList lead) (operandBytes form.RegField form.Rm)

    let private form width opcode regField rm : Form =
        { Prefix = []
          Width = width
          Opcode = opcode
          RegField = regField
          ForceRex = false
          Rm = rm }

    /// Opcodes of the two-operand form `op rm, reg` and the extension of `op rm, imm32`.
    let private arithmeticCodes (operation: ArithmeticOperation) : byte * (byte * byte) =
        match operation with
        | IntAdd -> 0x01uy, (0x81uy, 0uy)
        | IntOr -> 0x09uy, (0x81uy, 1uy)
        | IntAnd -> 0x21uy, (0x81uy, 4uy)
        | IntSub -> 0x29uy, (0x81uy, 5uy)
        | IntXor -> 0x31uy, (0x81uy, 6uy)
        | IntCompare -> 0x39uy, (0x81uy, 7uy)
        | IntTest -> 0x85uy, (0xF7uy, 0uy)

    let private arithmetic operation width destination operand : byte array =
        let byRegister, (byImmediate, extension) = arithmeticCodes operation

        match operand with
        | Reg source -> encodeForm (form width [ byRegister ] (Isa.number source) (Direct destination))
        | Imm value -> Array.append (encodeForm (form width [ byImmediate ] extension (Direct destination))) (immediate value)

    let private multiply width destination operand : byte array =
        let target = Isa.number destination

        match operand with
        | Reg source -> encodeForm (form width [ 0x0Fuy; 0xAFuy ] target (Direct source))
        | Imm value -> Array.append (encodeForm (form width [ 0x69uy ] target (Direct destination))) (immediate value)

    /// The shortest encoding that yields the full 64-bit value.
    let private constant register (value: uint64) : byte array =
        let number = Isa.number register
        let shortForm = [ 0xB8uy ||| low number ]
        let high = bit (isHigh number) RexB

        if value <= uint64 System.UInt32.MaxValue then
            Array.append (Array.ofList (rex high false @ shortForm)) (LittleEndian.bytes32 (uint32 value))
        elif Literals.fitsSigned32 value then
            Array.append (encodeForm (form Alu64 [ 0xC7uy ] 0uy (Direct register))) (immediate (int32 value))
        else
            Array.append (Array.ofList (rex (RexW ||| high) false @ shortForm)) (LittleEndian.bytes64 value)

    let private unary operation width register : byte array =
        let extension =
            match operation with
            | IntNot -> 2uy
            | IntNegate -> 3uy
            | IntDivide -> 6uy

        encodeForm (form width [ 0xF7uy ] extension (Direct register))

    let private shiftExtension (operation: ShiftOperation) : byte =
        match operation with
        | ShiftLeft -> 4uy
        | ShiftRight -> 5uy
        | ShiftRightSigned -> 7uy

    /// `rol r16, 8` leaves the upper 48 bits alone, which are zero in a zero-extended value.
    let private swapBytes (width: SwapWidth) register : byte array =
        let number = Isa.number register

        let bswap operandWidth =
            [| yield! rex (wide operandWidth ||| bit (isHigh number) RexB) false
               0x0Fuy
               0xC8uy ||| low number |]

        match width with
        | Swap16 ->
            let rotate = { form Alu32 [ 0xC1uy ] 0uy (Direct register) with Prefix = [ OperandSizePrefix ] }
            Array.append (encodeForm rotate) [| 8uy |]
        | Swap32 -> bswap Alu32
        | Swap64 -> bswap Alu64

    let private load (width: ScalarWidth) destination address displacement : byte array =
        let operandWidth, opcode =
            match width with
            | Bits8 -> Alu32, [ 0x0Fuy; 0xB6uy ]
            | Bits16 -> Alu32, [ 0x0Fuy; 0xB7uy ]
            | Bits32 -> Alu32, [ 0x8Buy ]
            | Bits64 -> Alu64, [ 0x8Buy ]

        encodeForm (form operandWidth opcode (Isa.number destination) (Memory(address, displacement)))

    let private store (width: ScalarWidth) address displacement source : byte array =
        let plain = form Alu32 [ 0x89uy ] (Isa.number source) (Memory(address, displacement))

        match width with
        | Bits8 ->
            { plain with
                Opcode = [ 0x88uy ]
                ForceRex = true }
        | Bits16 ->
            { plain with
                Prefix = [ OperandSizePrefix ] }
        | Bits32 -> plain
        | Bits64 -> { plain with Width = Alu64 }
        |> encodeForm

    let private conditionCode (condition: BranchCondition) : byte =
        match condition with
        | Below -> 0x2uy
        | AboveOrEqual -> 0x3uy
        | Equal -> 0x4uy
        | NotEqual -> 0x5uy
        | BelowOrEqual -> 0x6uy
        | Above -> 0x7uy
        | Less -> 0xCuy
        | GreaterOrEqual -> 0xDuy
        | LessOrEqual -> 0xEuy
        | Greater -> 0xFuy

    let private fixed' (bytes: byte array) : EncodedInstruction = { Bytes = bytes; Fixup = ValueNone }

    /// An instruction that ends in a 32-bit distance still to be filled in.
    let private relative (opcode: byte array) (target: FixupTarget) : EncodedInstruction =
        { Bytes = Array.append opcode (immediate 0)
          Fixup = ValueSome target }

    let private loadRodataAddress register symbol start : EncodedInstruction =
        let number = Isa.number register
        let prefix = RexBase ||| RexW ||| bit (isHigh number) RexR
        relative [| prefix; 0x8Duy; (low number <<< 3) ||| RmRipRelative |] (ToRodata(symbol, start))

    let encode (instruction: Asm) : EncodedInstruction =
        match instruction with
        | MoveRegister(width, destination, source) ->
            fixed' (encodeForm (form width [ 0x89uy ] (Isa.number source) (Direct destination)))
        | MoveConstant(register, value) -> fixed' (constant register value)
        | Arithmetic(operation, width, destination, operand) -> fixed' (arithmetic operation width destination operand)
        | Multiply(width, destination, operand) -> fixed' (multiply width destination operand)
        | UnaryArithmetic(operation, width, register) -> fixed' (unary operation width register)
        | ShiftConstant(operation, width, register, count) ->
            let shift = encodeForm (form width [ 0xC1uy ] (shiftExtension operation) (Direct register))
            fixed' (Array.append shift [| count |])
        | ShiftVariable(operation, width, register) ->
            fixed' (encodeForm (form width [ 0xD3uy ] (shiftExtension operation) (Direct register)))
        | SwapBytes(width, register) -> fixed' (swapBytes width register)
        | Load(width, destination, address, displacement) -> fixed' (load width destination address displacement)
        | Store(width, address, displacement, source) -> fixed' (store width address displacement source)
        | LoadRodataAddress(register, symbol, start) -> loadRodataAddress register symbol start
        | Jump label -> relative [| 0xE9uy |] (ToLabel label)
        | JumpIf(condition, label) -> relative [| 0x0Fuy; 0x80uy ||| conditionCode condition |] (ToLabel label)
        | CallFunction callee -> relative [| 0xE8uy |] (ToFunction callee)
        | CallExtern symbol -> relative [| 0xE8uy |] (ToExtern symbol)
        | PushFramePointer -> fixed' [| 0x55uy |]
        | PopFramePointer -> fixed' [| 0x5Duy |]
        | ReturnToCaller -> fixed' [| 0xC3uy |]
        | Trap -> fixed' [| 0x0Fuy; 0x0Buy |]
        | Mark _ -> fixed' [||]
