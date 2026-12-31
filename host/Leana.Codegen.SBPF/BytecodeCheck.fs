namespace Leana.Codegen.SBPF

open Leana.LLIR

/// Re-reads emitted bytecode and refuses anything outside Leana's sBPF v3 subset.
///
/// It knows nothing about how the code was generated, so a lowering mistake that produced a banned
/// encoding fails here instead of on chain. It is a compiler self-check, not a proof.
module BytecodeCheck =

    let private syscallHashes: Set<uint32> =
        Syscalls.all |> List.map (Syscalls.name >> Murmur3.hash) |> Set.ofList

    let private both opcode = [ opcode; opcode ||| Isa.RegisterSource ]

    let private aluOpcodes: Set<byte> =
        Isa.allAluOperations
        |> List.collect (fun operation ->
            both (Isa.ClassAlu32 ||| Isa.aluCode operation)
            @ both (Isa.ClassAlu64 ||| Isa.aluCode operation))
        |> Set.ofList

    let private unaryOpcodes: Set<byte> =
        Set.ofList [ Isa.ClassAlu32 ||| Isa.OperationNegate; Isa.ClassAlu64 ||| Isa.OperationNegate ]

    let private endianOpcodes: Set<byte> =
        Set.ofList (both (Isa.ClassAlu32 ||| Isa.OperationEndian))

    let private jumpOpcodes: Set<byte> =
        Isa.allComparisons
        |> List.collect (fun comparison ->
            both (Isa.ClassJump32 ||| Isa.jumpCode comparison)
            @ both (Isa.ClassJump64 ||| Isa.jumpCode comparison))
        |> Set.ofList

    let private memoryOpcodes (memoryClass: byte) : Set<byte> =
        Isa.allWidths |> List.map (Isa.memoryOpcode memoryClass) |> Set.ofList

    let private loads = memoryOpcodes Isa.ClassLoad
    let private stores = memoryOpcodes Isa.ClassStore
    let private immediateStores = memoryOpcodes Isa.ClassStoreImmediate

    let private accessBytes: Map<byte, int> =
        [ for memoryClass in [ Isa.ClassLoad; Isa.ClassStore; Isa.ClassStoreImmediate ] do
              for width in Isa.allWidths -> Isa.memoryOpcode memoryClass width, int (Widths.bytes width) ]
        |> Map.ofList

    let private isStore (slot: Slot) : bool =
        stores.Contains slot.Opcode || immediateStores.Contains slot.Opcode

    /// The address register of a memory access.
    let private baseRegister (slot: Slot) : byte voption =
        if loads.Contains slot.Opcode then ValueSome slot.Source
        elif isStore slot then ValueSome slot.Destination
        else ValueNone

    /// Memory addressed through r10 stays inside the function's own frame, below its top.
    ///
    /// The bound is the function's `FrameBytes`: docs/LLIR.md section 5, invariant 4 caps the emitted
    /// frame at "the LLIR header's frame_bytes", which is per function. That is never above the
    /// module-wide `stack_frame_bytes` of docs/LSBPF.md section 3, so it satisfies both.
    let private checkStackAccess (frameBytes: uint32) (slot: Slot) : Result<unit, BytecodeFault> =
        match baseRegister slot with
        | ValueSome register when register = Isa.FramePointer ->
            let offset = int slot.Offset
            let deepEnough = offset + accessBytes[slot.Opcode] <= 0
            let inFrame = offset >= -(int frameBytes) && deepEnough
            Results.require inFrame (StackAccessOutOfFrame offset)
        | ValueSome _
        | ValueNone -> Ok()

    let private isRegisterForm (slot: Slot) : bool = slot.Opcode &&& Isa.RegisterSource <> 0uy

    /// The operand fields an ALU or jump instruction leaves unused must be zero.
    let private operandIsCanonical (slot: Slot) : bool =
        if isRegisterForm slot then slot.Immediate = 0 else slot.Source = 0uy

    let private checkAluImmediate (slot: Slot) : Result<unit, BytecodeFault> =
        let operation = slot.Opcode &&& Isa.OperationMask
        let bits = if slot.Opcode &&& Isa.ClassMask = Isa.ClassAlu64 then 64 else 32
        let isOneOf operations = operations |> List.exists (fun item -> Isa.aluCode item = operation)

        if isRegisterForm slot then
            Ok()
        elif isOneOf [ AluLsh; AluRsh; AluArsh ] then
            Results.require (slot.Immediate >= 0 && slot.Immediate < bits) (ShiftOutOfRange slot.Immediate)
        elif isOneOf [ AluDiv; AluMod ] then
            Results.require (slot.Immediate <> 0) DivisionByZeroImmediate
        else
            Ok()

    let private checkRegisters (isStore: bool) (slot: Slot) : Result<unit, BytecodeFault> =
        result {
            do! Results.require (slot.Source <= Isa.FramePointer) (InvalidRegister slot.Source)
            do! Results.require (slot.Destination <= Isa.FramePointer) (InvalidRegister slot.Destination)
            do! Results.require (isStore || slot.Destination <> Isa.FramePointer) WriteToFramePointer
        }

    let private checkCall (slot: Slot) : Result<unit, BytecodeFault> =
        result {
            do! Results.require (slot.Destination = 0uy && slot.Offset = 0s) NonZeroUnusedField

            match slot.Source with
            | Isa.SyscallSource ->
                let hash = uint32 slot.Immediate
                do! Results.require (syscallHashes.Contains hash) (UnknownSyscallHash hash)
            | Isa.FunctionSource -> ()
            | other -> return! Error(InvalidRegister other)
        }

    let private isBareOpcode (slot: Slot) : bool =
        slot.Destination = 0uy && slot.Source = 0uy && slot.Immediate = 0

    let private checkEncoding (slot: Slot) : Result<unit, BytecodeFault> =
        let requireCanonical condition = Results.require condition NonZeroUnusedField

        match slot.Opcode with
        | opcode when aluOpcodes.Contains opcode ->
            result {
                do! requireCanonical (operandIsCanonical slot && slot.Offset = 0s)
                do! checkAluImmediate slot
            }
        | opcode when unaryOpcodes.Contains opcode ->
            requireCanonical (slot.Source = 0uy && slot.Offset = 0s && slot.Immediate = 0)
        | opcode when endianOpcodes.Contains opcode ->
            result {
                do! requireCanonical (slot.Source = 0uy && slot.Offset = 0s)
                do! Results.require (List.contains slot.Immediate [ 16; 32; 64 ]) (InvalidSwapWidth slot.Immediate)
            }
        | opcode when jumpOpcodes.Contains opcode -> requireCanonical (operandIsCanonical slot)
        | opcode when loads.Contains opcode || stores.Contains opcode -> requireCanonical (slot.Immediate = 0)
        | opcode when immediateStores.Contains opcode -> requireCanonical (slot.Source = 0uy)
        | Isa.LoadWide -> requireCanonical (slot.Source = 0uy && slot.Offset = 0s)
        | Isa.JumpAlways -> requireCanonical (isBareOpcode slot)
        | Isa.Call -> checkCall slot
        | Isa.Exit -> requireCanonical (isBareOpcode slot && slot.Offset = 0s)
        | opcode -> Error(IllegalOpcode opcode)

    /// The program counters of instructions, leaving out the second half of each `lddw`.
    let private instructionStarts (slots: Slot array) : Result<int list, SbpfError> =
        let rec walk pc starts =
            if pc >= slots.Length then
                Ok(List.rev starts)
            elif slots[pc].Opcode <> Isa.LoadWide then
                walk (pc + 1) (pc :: starts)
            else
                match Array.tryItem (pc + 1) slots with
                | None -> Error(IllegalBytecode(pc, IncompleteWideLoad))
                | Some second when second.Opcode <> 0uy || second.Destination <> 0uy || second.Source <> 0uy ->
                    Error(IllegalBytecode(pc, IncompleteWideLoad))
                | Some second when second.Offset <> 0s -> Error(IllegalBytecode(pc, IncompleteWideLoad))
                | Some _ -> walk (pc + 2) (pc :: starts)

        walk 0 []

    /// Where a jump or internal call at `pc` goes, if the instruction is one.
    let target (pc: int) (slot: Slot) : int voption =
        if slot.Opcode = Isa.JumpAlways || jumpOpcodes.Contains slot.Opcode then
            ValueSome(pc + 1 + int slot.Offset)
        elif slot.Opcode = Isa.Call && slot.Source = Isa.FunctionSource then
            ValueSome(pc + 1 + slot.Immediate)
        else
            ValueNone

    /// The entry of the function that holds `pc`.
    let private functionOf (entries: Set<int>) (pc: int) : int =
        entries |> Seq.filter (fun entry -> entry <= pc) |> Seq.fold max 0

    /// A call lands on a function's first instruction. A jump stays in its function, and goes
    /// backward only where a loop bound says so.
    let private checkFlow (text: AssembledText) entries pc (slot: Slot) goal : Result<unit, BytecodeFault> =
        let isAnnotated () =
            text.Loops |> List.exists (fun loop -> loop.BackEdgePc = pc && loop.HeaderPc = goal)

        if slot.Opcode = Isa.Call then
            Results.require (Set.contains goal entries) (CallNotToFunction goal)
        else
            result {
                let local = functionOf entries pc = functionOf entries goal
                do! Results.require local (JumpLeavesFunction goal)
                do! Results.require (goal > pc || isAnnotated ()) (UnannotatedBackwardJump goal)
            }

    let private checkTarget (text: AssembledText) entries (starts: Set<int>) pc slot : Result<unit, BytecodeFault> =
        match target pc slot with
        | ValueNone -> Ok()
        | ValueSome goal ->
            result {
                do! Results.require (goal >= 0 && goal < text.Slots.Length) (JumpOutOfText goal)
                do! Results.require (starts.Contains goal) (JumpIntoWideLoad goal)
                do! checkFlow text entries pc slot goal
            }

    /// No function may run on into the next one, or off the end of the text.
    let private checkEnds (slots: Slot array) (entries: Set<int>) : Result<unit, SbpfError> =
        let ends pc =
            pc >= 0 && (slots[pc].Opcode = Isa.Exit || slots[pc].Opcode = Isa.JumpAlways)

        entries
        |> Set.remove 0
        |> Set.add slots.Length
        |> Set.toList
        |> Results.iter (fun next -> Results.require (ends (next - 1)) (IllegalBytecode(next - 1, FallsOffTheEnd)))

    /// `frames` holds the `FrameBytes` of every function in the text.
    let check (frames: Map<FunctionId, uint32>) (text: AssembledText) : Result<unit, SbpfError> =
        result {
            let! starts = instructionStarts text.Slots
            let startSet = Set.ofList starts
            let entries = text.Functions |> Map.values |> Set.ofSeq
            let frameAt = text.Functions |> Map.toList |> List.map (fun (func, entry) -> entry, frames[func]) |> Map.ofList

            let checkOne pc =
                let slot = text.Slots[pc]

                result {
                    do! checkEncoding slot
                    do! checkRegisters (isStore slot) slot
                    do! checkStackAccess frameAt[functionOf entries pc] slot
                    do! checkTarget text entries startSet pc slot
                }
                |> Result.mapError (fun fault -> IllegalBytecode(pc, fault))

            do! Results.iter checkOne starts
            do! checkEnds text.Slots entries
        }
