namespace Leana.Codegen.SBPF

open Leana.LLIR

type Label =
    | FunctionStart of FunctionId
    | BlockStart of FunctionId * BlockId
    /// Code that prepares the taken edge of a block's conditional branch.
    | TakenEdge of FunctionId * BlockId

type AsmOperand =
    | Reg of Register
    | Imm of int32

/// Symbolic sBPF v3 code. Each case is one instruction, except `Mark`, which is none.
type Asm =
    | Alu of AluWidth * AluOperation * destination: Register * AsmOperand
    | Negate of AluWidth * Register
    | ToBigEndian of SwapWidth * Register
    | LoadConstant of Register * uint64
    | LoadMemory of ScalarWidth * destination: Register * address: Register * offset: int16
    | StoreMemory of ScalarWidth * address: Register * offset: int16 * source: Register
    | JumpIf of AluWidth * Comparison * left: Register * right: AsmOperand * Label
    | Jump of Label
    /// The only backward jump, carrying the trip bound of its loop.
    | JumpBack of Label * maxTrips: uint32
    | CallFunction of FunctionId
    | CallSyscall of Syscall * maxLength: uint32
    | ExitFunction
    | Mark of Label

/// What an item contributes besides its encoding.
type AsmRole =
    | LabelMark of Label
    | LoopBackEdge of header: Label * maxTrips: uint32
    | SyscallCall of Syscall * maxLength: uint32
    | PlainInstruction

type LoopBound =
    { BackEdgePc: int
      HeaderPc: int
      MaxTrips: uint32 }

type SyscallSite =
    { Pc: int
      Syscall: Syscall
      MaxLength: uint32 }

/// Placed bytecode with the facts the CU analysis needs and cannot read from the bytes.
type AssembledText =
    { Slots: Slot array
      Loops: LoopBound list
      Syscalls: SyscallSite list
      Functions: Map<FunctionId, int> }

module Assembler =

    let roleOf (item: Asm) : AsmRole =
        match item with
        | Mark label -> LabelMark label
        | JumpBack(header, maxTrips) -> LoopBackEdge(header, maxTrips)
        | CallSyscall(syscall, maxLength) -> SyscallCall(syscall, maxLength)
        | Alu _
        | Negate _
        | ToBigEndian _
        | LoadConstant _
        | LoadMemory _
        | StoreMemory _
        | JumpIf _
        | Jump _
        | CallFunction _
        | ExitFunction -> PlainInstruction

    let private slotCount (item: Asm) : int =
        match item with
        | Mark _ -> 0
        | LoadConstant _ -> 2
        | Alu _
        | Negate _
        | ToBigEndian _
        | LoadMemory _
        | StoreMemory _
        | JumpIf _
        | Jump _
        | JumpBack _
        | CallFunction _
        | CallSyscall _
        | ExitFunction -> 1

    let private empty: Slot =
        { Opcode = 0uy
          Destination = 0uy
          Source = 0uy
          Offset = 0s
          Immediate = 0 }

    /// An opcode of the given class with its second operand filled in.
    let private withOperand (opcode: byte) (operand: AsmOperand) : Slot =
        match operand with
        | Reg register ->
            { empty with
                Opcode = opcode ||| Isa.RegisterSource
                Source = Isa.number register }
        | Imm value ->
            { empty with
                Opcode = opcode
                Immediate = value }

    let private swapBits (width: SwapWidth) : int = Widths.bits (Widths.ofSwap width)

    let private wideSlots register (value: uint64) : Slot list =
        [ { empty with
              Opcode = Isa.LoadWide
              Destination = Isa.number register
              Immediate = int32 (uint32 value) }
          { empty with
              Immediate = int32 (uint32 (value >>> 32)) } ]

    let private jumpOffset (labels: Map<Label, int>) (pc: int) (target: Label) : Result<int16, SbpfError> =
        let distance = labels[target] - (pc + 1)
        let fits = distance >= int System.Int16.MinValue && distance <= int System.Int16.MaxValue
        Results.require fits (BranchTooFar distance) |> Result.map (fun () -> int16 distance)

    let private jumpSlot labels pc target (slot: Slot) : Result<Slot list, SbpfError> =
        jumpOffset labels pc target |> Result.map (fun offset -> [ { slot with Offset = offset } ])

    let private callSlot source immediate : Slot =
        { empty with
            Opcode = Isa.Call
            Source = source
            Immediate = immediate }

    let private encode (labels: Map<Label, int>) (pc: int, item: Asm) : Result<Slot list, SbpfError> =
        match item with
        | Mark _ -> Ok []
        | Alu(width, operation, destination, operand) ->
            let slot = withOperand (Isa.aluClass width ||| Isa.aluCode operation) operand
            Ok [ { slot with Destination = Isa.number destination } ]
        | Negate(width, register) ->
            let opcode = Isa.aluClass width ||| Isa.OperationNegate
            Ok [ { empty with Opcode = opcode; Destination = Isa.number register } ]
        | ToBigEndian(width, register) ->
            let opcode = Isa.ClassAlu32 ||| Isa.OperationEndian ||| Isa.RegisterSource
            let slot = { empty with Opcode = opcode; Immediate = swapBits width }
            Ok [ { slot with Destination = Isa.number register } ]
        | LoadConstant(register, value) -> Ok(wideSlots register value)
        | LoadMemory(width, destination, address, offset) ->
            Ok
                [ { empty with
                      Opcode = Isa.memoryOpcode Isa.ClassLoad width
                      Destination = Isa.number destination
                      Source = Isa.number address
                      Offset = offset } ]
        | StoreMemory(width, address, offset, source) ->
            Ok
                [ { empty with
                      Opcode = Isa.memoryOpcode Isa.ClassStore width
                      Destination = Isa.number address
                      Source = Isa.number source
                      Offset = offset } ]
        | JumpIf(width, comparison, left, right, target) ->
            let slot = withOperand (Isa.jumpClass width ||| Isa.jumpCode comparison) right
            jumpSlot labels pc target { slot with Destination = Isa.number left }
        | Jump target
        | JumpBack(target, _) -> jumpSlot labels pc target { empty with Opcode = Isa.JumpAlways }
        | CallFunction callee -> Ok [ callSlot Isa.FunctionSource (labels[FunctionStart callee] - (pc + 1)) ]
        | CallSyscall(syscall, _) -> Ok [ callSlot Isa.SyscallSource (int32 (Murmur3.hash (Syscalls.name syscall))) ]
        | ExitFunction -> Ok [ { empty with Opcode = Isa.Exit } ]

    let private loopBound (labels: Map<Label, int>) (pc, item) : LoopBound option =
        match roleOf item with
        | LoopBackEdge(header, maxTrips) ->
            Some
                { BackEdgePc = pc
                  HeaderPc = labels[header]
                  MaxTrips = maxTrips }
        | LabelMark _
        | SyscallCall _
        | PlainInstruction -> None

    let private syscallSite (pc, item) : SyscallSite option =
        match roleOf item with
        | SyscallCall(syscall, maxLength) ->
            Some
                { Pc = pc
                  Syscall = syscall
                  MaxLength = maxLength }
        | LabelMark _
        | LoopBackEdge _
        | PlainInstruction -> None

    let private labelAt (pc, item) : (Label * int) option =
        match roleOf item with
        | LabelMark label -> Some(label, pc)
        | LoopBackEdge _
        | SyscallCall _
        | PlainInstruction -> None

    let private functionStart (label, pc) : (FunctionId * int) option =
        match label with
        | FunctionStart func -> Some(func, pc)
        | BlockStart _
        | TakenEdge _ -> None

    let assemble (items: Asm list) : Result<AssembledText, SbpfError> =
        let placed = items |> List.mapFold (fun pc item -> (pc, item), pc + slotCount item) 0 |> fst
        let marks = List.choose labelAt placed
        let labels = Map.ofList marks

        placed
        |> Results.map (encode labels)
        |> Result.map (fun slots ->
            { Slots = slots |> List.concat |> Array.ofList
              Loops = List.choose (loopBound labels) placed
              Syscalls = List.choose syscallSite placed
              Functions = marks |> List.choose functionStart |> Map.ofList })
