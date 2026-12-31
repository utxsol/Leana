namespace Leana.Codegen.SBPF

open Leana.LLIR

/// What the lowering of one function needs to look up.
type internal FunctionContext =
    { Function: Function
      Placement: Placement<Register>
      /// The spill cell after the allocated ones, where `sol_memcmp_` leaves its answer.
      CompareCell: int
      Rodata: Map<RodataId, uint32> }

/// Moving values between registers, frame cells and constants.
///
/// r0 and r5 are scratch: neither is ever a value's home. r5 still carries a fifth argument, so
/// sequences that set up arguments or receive parameters use only r0.
module internal Moves =

    [<Literal>]
    let private CellBytes = 8

    let registers: RegisterFile<Register> =
        { Volatile = [ R1; R2; R3; R4 ]
          Preserved = [ R6; R7; R8; R9 ] }

    let arguments: Register list = [ R1; R2; R3; R4; R5 ]

    let cellOffset (cell: int) : int16 = int16 (-CellBytes * (cell + 1))

    let private moveRegister destination source : Asm list =
        if destination = source then [] else [ Alu(Alu64, AluMov, destination, Reg source) ]

    let private loadConstant (destination: Register) (value: uint64) : Asm list =
        if Literals.fitsSigned32 value then
            [ Alu(Alu64, AluMov, destination, Imm(int32 value)) ]
        else
            [ LoadConstant(destination, value) ]

    /// Adds a byte count, in several steps if it exceeds the signed immediate.
    let rec addBytes (destination: Register) (bytes: uint32) : Asm list =
        if bytes = 0u then
            []
        else
            let step = min bytes (uint32 System.Int32.MaxValue)
            Alu(Alu64, AluAdd, destination, Imm(int32 step)) :: addBytes destination (bytes - step)

    let private readHome destination (home: Home<Register>) : Asm list =
        match home with
        | InRegister register -> moveRegister destination register
        | Spilled cell -> [ LoadMemory(Bits64, destination, R10, cellOffset cell) ]

    let read (destination: Register) (source: MoveSource<Register>) : Asm list =
        match source with
        | FromHome home -> readHome destination home
        | FromHomePlus(home, bytes) -> readHome destination home @ addBytes destination bytes
        | FromConstant value -> loadConstant destination value
        | FromFrame depth -> moveRegister destination R10 @ [ Alu(Alu64, AluAdd, destination, Imm(-depth)) ]

    let write (home: Home<Register>) (source: Register) : Asm list =
        match home with
        | InRegister register -> moveRegister register source
        | Spilled cell -> [ StoreMemory(Bits64, R10, cellOffset cell, source) ]

    let private copyPlace destination source : Asm list =
        match destination, source with
        | InRegister register, _ -> readHome register source
        | Spilled _, InRegister register -> write destination register
        | Spilled _, Spilled _ -> readHome R5 source @ write destination R5

    let private finishMove (destination: Home<Register>, source: MoveSource<Register>) : Asm list =
        match source, destination with
        | FromHome _, _ -> []
        | FromHomePlus(_, bytes), InRegister register -> addBytes register bytes
        | FromHomePlus(_, bytes), Spilled _ -> readHome R5 destination @ addBytes R5 bytes @ write destination R5
        | (FromConstant _ | FromFrame _), InRegister register -> read register source
        | (FromConstant _ | FromFrame _), Spilled _ -> read R5 source @ write destination R5

    let parallelMove (moves: Move<Register> list) : Asm list = Placement.inOrder R0 copyPlace finishMove moves

    let homeOf (context: FunctionContext) (value: ValueId) : Home<Register> = Placement.homeOf context.Placement value

    let sourceOf (context: FunctionContext) (operand: Operand) : MoveSource<Register> =
        Placement.sourceOf context.Placement operand

    /// Puts sources into r1, r2, ... in order.
    let passArguments (sources: MoveSource<Register> list) : Asm list =
        List.zip (arguments |> List.take sources.Length |> List.map InRegister) sources
        |> parallelMove
