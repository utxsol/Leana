namespace Leana.Codegen.SBPF

open Leana.LLIR

/// What the lowering of one function needs to look up.
type internal FunctionContext =
    { Function: Function
      Facts: FunctionFacts
      Homes: Map<ValueId, Home<Register>>
      /// Distance of each slot's first byte below r10.
      SlotDepths: Map<SlotId, uint32>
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

    /// Something a move can read.
    type Source =
        | FromHome of Home<Register>
        | FromHomePlus of Home<Register> * bytes: uint32
        | FromConstant of uint64
        | FromFrame of depth: int

    let cellOffset (cell: int) : int16 = int16 (-CellBytes * (cell + 1))

    let private moveRegister destination source : Asm list =
        if destination = source then [] else [ Alu(Alu64, AluMov, destination, Reg source) ]

    let loadConstant (destination: Register) (value: uint64) : Asm list =
        if Isa.fitsImmediate value then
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

    let read (destination: Register) (source: Source) : Asm list =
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

    /// Everything that is not a plain copy waits until the copies are done, because it reads
    /// nothing that a copy could still need and its destination may be a copy's source.
    let private finishMove (destination: Home<Register>, source: Source) : Asm list =
        match source, destination with
        | FromHome _, _ -> []
        | FromHomePlus(_, bytes), InRegister register -> addBytes register bytes
        | FromHomePlus(_, bytes), Spilled _ -> readHome R5 destination @ addBytes R5 bytes @ write destination R5
        | (FromConstant _ | FromFrame _), InRegister register -> read register source
        | (FromConstant _ | FromFrame _), Spilled _ -> read R5 source @ write destination R5

    /// Performs all moves as if at once.
    let parallelMove (moves: (Home<Register> * Source) list) : Asm list =
        let copies =
            moves
            |> List.choose (fun (destination, source) ->
                match source with
                | FromHome home
                | FromHomePlus(home, _) -> Some(destination, home)
                | FromConstant _
                | FromFrame _ -> None)

        let copied = ParallelMove.sequence (InRegister R0) copies
        List.collect (fun (d, s) -> copyPlace d s) copied @ List.collect finishMove moves

    // ---- Looking values up ----

    let homeOf (context: FunctionContext) (value: ValueId) : Home<Register> = context.Homes[value]

    let private regionSource (context: FunctionContext) (address: Address) : Source =
        match address with
        | Based(root, 0u) -> FromHome(homeOf context root)
        | Based(root, delta) -> FromHomePlus(homeOf context root, delta)
        | OnStack window -> FromFrame(int context.SlotDepths[window.Slot] - int window.Start)

    /// The run-time value of an operand, or nothing for tokens and stack-slot regions, whose block
    /// parameters need no value.
    let sourceOf (context: FunctionContext) (operand: Operand) : Source =
        match operand with
        | Literal value -> FromConstant value
        | Value value ->
            match context.Facts.Addresses.TryFind value with
            | Some address -> regionSource context address
            | None -> FromHome(homeOf context value)

    /// Puts sources into r1, r2, ... in order.
    let passArguments (sources: Source list) : Asm list =
        List.zip (arguments |> List.take sources.Length |> List.map InRegister) sources
        |> parallelMove
