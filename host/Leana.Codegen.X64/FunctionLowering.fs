namespace Leana.Codegen.X64

open Leana.LLIR

type internal LoweredFunction =
    { Function: Function
      Code: Asm list
      /// Callee-saved registers the prologue stores, in that order.
      Saved: Register list }

/// Lowers whole functions: frame, parameters, block order, edges and returns.
module internal FunctionLowering =

    open Moves

    let private edgeMoves (context: FunctionContext) (edge: Edge) : Asm list =
        Placement.edgeMoves context.Placement edge |> parallelMove context

    let private jumpTo (next: BlockId voption) target : Asm list =
        if next = ValueSome target then [] else [ Jump(BlockStart target) ]

    /// `if condition then taken else fallthrough`, with each edge's moves on its own path.
    let private lowerFork context block condition (taken: Edge) next (fallthrough: Edge) : Asm list =
        Lowering.lowerCondition context condition (TakenEdge block)
        @ edgeMoves context fallthrough
        @ [ Jump(BlockStart fallthrough.Target); Mark(TakenEdge block) ]
        @ edgeMoves context taken
        @ jumpTo next taken.Target

    let private lowerTerminator (context: FunctionContext) next (block: Block) : Asm list =
        match block.Terminator with
        | Branch edge -> edgeMoves context edge @ jumpTo next edge.Target
        | BranchIf(condition, whenTrue, whenFalse) -> lowerFork context block.Id condition whenTrue next whenFalse
        | BranchLoopBack loop -> lowerFork context block.Id loop.Condition loop.Header next loop.Exit
        | Return(values, _) ->
            let leave = if ValueOption.isNone next then [] else [ Jump Epilogue ]
            passIn context [ Rax; Rdx ] values @ leave
        | TrapAbort _ -> [ Trap ]

    let private lowerBlock context (block: Block, next: BlockId voption) : Result<Asm list, X64Error> =
        block.Instructions
        |> Results.map (Lowering.lowerInstruction context)
        |> Result.map (fun body -> Mark(BlockStart block.Id) :: List.concat body @ lowerTerminator context next block)

    // ---- Frame ----

    let private prologue (context: FunctionContext) : Asm list =
        let frame = int32 context.Function.Frame.FrameBytes
        let reserve = if frame = 0 then [] else [ Arithmetic(IntSub, Alu64, Rsp, Imm frame) ]
        let saves = context.Saved |> List.mapi (fun index register -> Store(Bits64, Rbp, savedOffset index, register))

        [ PushFramePointer
          Mark CallerFrameSaved
          MoveRegister(Alu64, Rbp, Rsp)
          Mark FrameAnchored ]
        @ reserve
        @ saves
        @ [ Mark RegistersSaved ]

    /// The only way out of a function that returns, placed at its end.
    let private epilogue (context: FunctionContext) : Asm list =
        let frame = int32 context.Function.Frame.FrameBytes
        let release = if frame = 0 then [] else [ Arithmetic(IntAdd, Alu64, Rsp, Imm frame) ]

        let restores =
            context.Saved
            |> List.mapi (fun index register -> Load(Bits64, register, Rbp, savedOffset index))
            |> List.rev

        Mark Epilogue
        :: restores
        @ release
        @ [ PopFramePointer; Mark FrameReleased; ReturnToCaller ]

    let private returns (func: Function) : bool =
        func.Blocks
        |> List.exists (fun block ->
            match block.Terminator with
            | Return _ -> true
            | Branch _
            | BranchIf _
            | BranchLoopBack _
            | TrapAbort _ -> false)

    /// A C caller leaves the upper bits of a narrow argument undefined, so an exported function
    /// clears them. Internal callers always pass zero-extended values.
    let private narrowParameters (func: Function) : Asm list =
        let clear (valueType, register) =
            match valueType with
            | Scalar width -> Lowering.zeroExtend width register
            | Region _
            | StackToken _
            | CuToken -> []

        match func.Visibility with
        | Internal -> []
        | ExportedEntrypoint ->
            List.zip func.Parameters (List.take func.Parameters.Length Isa.arguments)
            |> List.collect clear

    let private contextOf (facts: FunctionFacts) (func: Function) : Result<FunctionContext, X64Error> =
        let allocation = Allocation.allocate registers Lowering.clobbersVolatile facts
        let used = allocation.Homes |> Map.toList |> List.map snd
        let saved = Isa.calleeSaved |> List.filter (fun register -> List.contains (InRegister register) used)
        let needed, available = spillBytes saved.Length allocation.SpillCells, func.Frame.SpillBytes

        Results.require (needed <= available) (FrameBudgetExceeded(func.Id, needed, available))
        |> Result.map (fun () ->
            { Function = func
              Placement =
                { Facts = facts
                  Homes = allocation.Homes
                  SlotDepths = FrameLayout.slotDepths func.Frame }
              Saved = saved })

    let lower (facts: FunctionFacts) (func: Function) : Result<LoweredFunction, X64Error> =
        result {
            let! context = contextOf facts func
            let order = facts.Flow.Order
            let next = (order.Tail |> List.map (fun block -> ValueSome block.Id)) @ [ ValueNone ]
            let received = Placement.parameterMoves context.Placement Isa.arguments order.Head |> parallelMove context
            let! blocks = List.zip order next |> Results.map (lowerBlock context)

            return
                { Function = func
                  Code =
                    prologue context
                    @ narrowParameters func
                    @ received
                    @ List.concat blocks
                    @ (if returns func then epilogue context else [])
                  Saved = context.Saved }
        }
