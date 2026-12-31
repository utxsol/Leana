namespace Leana.Codegen.SBPF

open Leana.LLIR

/// Lowers whole functions: parameters, block order, edges and returns.
module internal FunctionLowering =

    open Moves

    [<Literal>]
    let private CellBytes = 8u

    /// Moves an edge's arguments into the homes of the target's parameters.
    let private edgeMoves (context: FunctionContext) (edge: Edge) : Asm list =
        Placement.edgeMoves context.Placement edge |> parallelMove

    let private blockLabel (context: FunctionContext) block : Label = BlockStart(context.Function.Id, block)

    let private jumpTo (context: FunctionContext) (next: BlockId voption) target : Asm list =
        if next = ValueSome target then [] else [ Jump(blockLabel context target) ]

    /// `if condition then taken else fallthrough`, with each edge's moves on its own path.
    let private lowerFork (context: FunctionContext) block condition (taken: Asm list) (fallthrough: Edge) : Asm list =
        let label = TakenEdge(context.Function.Id, block)

        Lowering.lowerCondition context condition label
        @ edgeMoves context fallthrough
        @ [ Jump(blockLabel context fallthrough.Target); Mark label ]
        @ taken

    /// At program exit only r0 has a meaning: an entry's second component, the input region, already
    /// belongs to the VM.
    let private lowerReturn (context: FunctionContext) (values: Operand list) : Asm list =
        returnResults context (List.map (sourceOf context) values) @ [ ExitFunction ]

    let private lowerTerminator (context: FunctionContext) next (block: Block) : Asm list =
        match block.Terminator with
        | Branch edge -> edgeMoves context edge @ jumpTo context next edge.Target
        | BranchIf(condition, whenTrue, whenFalse) ->
            let taken = edgeMoves context whenTrue @ jumpTo context next whenTrue.Target
            lowerFork context block.Id condition taken whenFalse
        | BranchLoopBack loop ->
            let back = JumpBack(blockLabel context loop.Header.Target, loop.MaxTrips)
            lowerFork context block.Id loop.Condition (edgeMoves context loop.Header @ [ back ]) loop.Exit
        | Return(values, _) -> lowerReturn context values
        // `abort` never returns. The exit keeps the end of the code well formed.
        | TrapAbort _ -> [ CallSyscall(Abort, 0u); ExitFunction ]

    let private lowerBlock (context: FunctionContext) prologue (block: Block, next: BlockId voption) : Asm list =
        Mark(blockLabel context block.Id)
        :: prologue
        @ List.collect (Lowering.lowerInstruction context) block.Instructions
        @ lowerTerminator context next block

    let private receiveParameters (context: FunctionContext) (entry: Block) : Asm list =
        Placement.parameterMoves context.Placement arguments entry |> parallelMove

    /// The units a block's code can use, not counting callees.
    let private emittedCost (code: Asm list) : uint64 =
        code
        |> List.sumBy (fun item ->
            match Assembler.roleOf item with
            | LabelMark _ -> 0UL
            | SyscallCall(syscall, length) ->
                1UL + ValueOption.defaultValue 0UL (Syscalls.worstCaseCost syscall length)
            | LoopBackEdge _
            | PlainInstruction -> 1UL)

    let private checkCharge (func: Function) (block: Block, code: Asm list) : Result<unit, SbpfError> =
        let emitted = emittedCost code
        Results.require (emitted <= block.CuCharge) (CuChargeExceeded(func.Id, block.Id, emitted, block.CuCharge))

    let private usesCompare (func: Function) : bool =
        func.Blocks
        |> List.exists (fun block ->
            block.Instructions
            |> List.exists (fun instruction ->
                match Operations.impliedSyscall instruction with
                | ValueSome(syscall, _) -> syscall = SolMemcmp
                | ValueNone -> false))

    let private contextOf returnRegisters (rodata: Map<RodataId, uint32>) (facts: FunctionFacts) (func: Function) =
        let allocation = Allocation.allocate registers Lowering.clobbersVolatile facts
        let cells = allocation.SpillCells + (if usesCompare func then 1 else 0)
        let needed = CellBytes * uint32 cells
        let available = func.Frame.SpillBytes

        Results.require (needed <= available) (FrameBudgetExceeded(func.Id, needed, available))
        |> Result.map (fun () ->
            { Function = func
              Placement =
                { Facts = facts
                  Homes = allocation.Homes
                  SlotDepths = FrameLayout.slotDepths func.Frame }
              ReturnRegisters = returnRegisters
              CompareCell = allocation.SpillCells
              Rodata = rodata })

    let lower returnRegisters (rodata: Map<RodataId, uint32>) (facts: FunctionFacts) (func: Function) : Result<Asm list, SbpfError> =
        result {
            let! context = contextOf returnRegisters rodata facts func
            let order = facts.Flow.Order
            let next = (order.Tail |> List.map (fun block -> ValueSome block.Id)) @ [ ValueNone ]

            let blocks =
                List.zip order next
                |> List.mapi (fun index (block, next) ->
                    let prologue = if index = 0 then receiveParameters context block else []
                    block, lowerBlock context prologue (block, next))

            do! Results.iter (checkCharge func) blocks
            return Mark(FunctionStart func.Id) :: List.collect snd blocks
        }
