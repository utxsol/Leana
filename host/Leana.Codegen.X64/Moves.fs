namespace Leana.Codegen.X64

open Leana.LLIR

/// What the lowering of one function needs to look up.
type internal FunctionContext =
    { Function: Function
      Placement: Placement<Register>
      /// Callee-saved registers this function uses, saved at [rbp - 8], [rbp - 16], ...
      Saved: Register list }

/// Moving values between registers, frame cells and constants.
///
/// rax, rcx, rdx, r10 and r11 are never a value's home: division and shifts need the first three,
/// and docs/LX64-ABI.md section 3 reserves the other two for lowering.
module internal Moves =

    [<Literal>]
    let private CellBytes = 8

    let registers: RegisterFile<Register> =
        { Volatile = [ Rdi; Rsi; R8; R9 ]
          Preserved = Isa.calleeSaved }

    let savedOffset (index: int) : int32 = -CellBytes * (index + 1)

    /// Spill cells sit right below the saved registers.
    let private cellOffset (context: FunctionContext) (cell: int) : int32 = savedOffset (context.Saved.Length + cell)

    let spillBytes (savedRegisters: int) (cells: int) : uint32 = uint32 (CellBytes * (savedRegisters + cells))

    let moveRegister (destination: Register) (source: Register) : Asm list =
        if destination = source then [] else [ MoveRegister(Alu64, destination, source) ]

    /// Adds a byte count, in several steps if it exceeds the signed immediate.
    let rec addBytes (destination: Register) (bytes: uint32) : Asm list =
        if bytes = 0u then
            []
        else
            let step = min bytes (uint32 System.Int32.MaxValue)
            Arithmetic(IntAdd, Alu64, destination, Imm(int32 step)) :: addBytes destination (bytes - step)

    let private readHome context destination (home: Home<Register>) : Asm list =
        match home with
        | InRegister register -> moveRegister destination register
        | Spilled cell -> [ Load(Bits64, destination, Rbp, cellOffset context cell) ]

    let read (context: FunctionContext) (destination: Register) (source: MoveSource<Register>) : Asm list =
        match source with
        | FromHome home -> readHome context destination home
        | FromHomePlus(home, bytes) -> readHome context destination home @ addBytes destination bytes
        | FromConstant value -> [ MoveConstant(destination, value) ]
        | FromFrame depth -> moveRegister destination Rbp @ [ Arithmetic(IntSub, Alu64, destination, Imm depth) ]

    let write (context: FunctionContext) (home: Home<Register>) (source: Register) : Asm list =
        match home with
        | InRegister register -> moveRegister register source
        | Spilled cell -> [ Store(Bits64, Rbp, cellOffset context cell, source) ]

    let private copyPlace context destination source : Asm list =
        match destination, source with
        | InRegister register, _ -> readHome context register source
        | Spilled _, InRegister register -> write context destination register
        | Spilled _, Spilled _ -> readHome context R10 source @ write context destination R10

    let private finishMove context (destination: Home<Register>, source: MoveSource<Register>) : Asm list =
        match source, destination with
        | FromHome _, _ -> []
        | FromHomePlus(_, bytes), InRegister register -> addBytes register bytes
        | FromHomePlus(_, bytes), Spilled _ ->
            readHome context R10 destination @ addBytes R10 bytes @ write context destination R10
        | (FromConstant _ | FromFrame _), InRegister register -> read context register source
        | (FromConstant _ | FromFrame _), Spilled _ -> read context R10 source @ write context destination R10

    /// Performs all moves as if at once. Uses r10 and r11.
    let parallelMove (context: FunctionContext) (moves: Move<Register> list) : Asm list =
        Placement.inOrder R11 (copyPlace context) (finishMove context) moves

    let homeOf (context: FunctionContext) (value: ValueId) : Home<Register> = Placement.homeOf context.Placement value

    let sourceOf (context: FunctionContext) (operand: Operand) : MoveSource<Register> =
        Placement.sourceOf context.Placement operand

    /// Puts operands into the given registers, in order.
    let passIn (context: FunctionContext) (targets: Register list) (operands: Operand list) : Asm list =
        List.zip (targets |> List.take operands.Length |> List.map InRegister) (operands |> List.map (sourceOf context))
        |> parallelMove context
