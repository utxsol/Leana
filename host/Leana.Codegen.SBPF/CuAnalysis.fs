namespace Leana.Codegen.SBPF

open Leana.LLIR

/// The static worst-case compute units of emitted bytecode (docs/LSBPF.md section 6).
///
/// It works from the bytecode itself, with only loop trip bounds and syscall length bounds added,
/// so it prices what is really emitted rather than what the lowering meant to emit.
module CuAnalysis =

    type private BasicBlock =
        { Start: int
          Cost: uint64
          Forward: int list
          /// Set when the block ends in an annotated backward jump.
          Loop: LoopBound voption }

    let private isTransfer (slot: Slot) : bool =
        slot.Opcode <> Isa.Call
        && (slot.Opcode = Isa.Exit || slot.Opcode = Isa.JumpAlways || ValueOption.isSome (BytecodeCheck.target 0 slot))

    let private slotsOf (slot: Slot) : int = if slot.Opcode = Isa.LoadWide then 2 else 1

    let private instructionPcs (slots: Slot array) first last : int list =
        List.unfold (fun pc -> if pc >= last then None else Some(pc, pc + slotsOf slots[pc])) first

    /// Basic blocks start at the function, at every jump target and after every jump.
    let private leaders (slots: Slot array) (pcs: int list) : int list =
        let fromTransfer pc =
            let slot = slots[pc]
            if isTransfer slot then (pc + 1) :: ValueOption.toList (BytecodeCheck.target pc slot) else []

        let inFunction = Set.ofList pcs
        pcs.Head :: List.collect fromTransfer pcs |> List.filter inFunction.Contains |> List.distinct |> List.sort

    let private successors (slots: Slot array) (pc: int) : int list =
        let slot = slots[pc]
        let next = pc + slotsOf slot

        if slot.Opcode = Isa.Exit then []
        elif slot.Opcode = Isa.Call then [ next ]
        else
            match BytecodeCheck.target pc slot with
            | ValueNone -> [ next ]
            | ValueSome goal when slot.Opcode = Isa.JumpAlways -> [ goal ]
            | ValueSome goal -> [ goal; next ]

    /// One unit per instruction, plus what a syscall meters or a callee can use.
    let private instructionCost (text: AssembledText) (calleeCost: int -> uint64) (pc: int) : uint64 =
        let slot = text.Slots[pc]

        if slot.Opcode <> Isa.Call then
            1UL
        elif slot.Source = Isa.FunctionSource then
            WorstCase.add 1UL (calleeCost (pc + 1 + slot.Immediate))
        else
            let site = text.Syscalls |> List.find (fun site -> site.Pc = pc)

            // The compiler refuses syscalls without a cost before it emits them.
            Syscalls.worstCaseCost site.Syscall site.MaxLength
            |> ValueOption.defaultValue System.UInt64.MaxValue
            |> WorstCase.add 1UL

    let private basicBlocks (text: AssembledText) calleeCost first last : BasicBlock list =
        let pcs = instructionPcs text.Slots first last
        let starts = leaders text.Slots pcs
        let ends = starts.Tail @ [ last ]

        List.zip starts ends
        |> List.map (fun (start, finish) ->
            let body = instructionPcs text.Slots start finish
            let final = List.last body

            { Start = start
              Cost = body |> List.map (instructionCost text calleeCost) |> List.fold WorstCase.add 0UL
              Forward = successors text.Slots final |> List.filter (fun next -> next > final)
              Loop =
                text.Loops
                |> List.tryFind (fun loop -> loop.BackEdgePc = final)
                |> ValueOption.ofOption })

    let private functionCost (text: AssembledText) calleeCost first last : uint64 =
        let blocks = basicBlocks text calleeCost first last
        let byStart = blocks |> List.map (fun block -> block.Start, block) |> Map.ofList

        let loops =
            blocks
            |> List.choose (fun block ->
                block.Loop
                |> ValueOption.map (fun loop ->
                    { LoopSpan.Header = loop.HeaderPc
                      Latch = block.Start
                      MaxTrips = uint64 loop.MaxTrips })
                |> ValueOption.toOption)

        WorstCase.cost
            { Order = List.map _.Start blocks
              Forward = fun start -> byStart[start].Forward
              Cost = fun start -> byStart[start].Cost
              Loops = loops }

    /// Prices the functions in the given order, which must list callees before their callers.
    let analyze (text: AssembledText) (bottomUp: FunctionId list) : Map<FunctionId, uint64> =
        let starts = text.Functions |> Map.toList |> List.map snd |> List.sort

        let endOf start =
            starts |> List.tryFind (fun other -> other > start) |> Option.defaultValue text.Slots.Length

        let price (byPc: Map<int, uint64>, priced: Map<FunctionId, uint64>) func =
            let start = text.Functions[func]
            let cost = functionCost text (fun pc -> byPc[pc]) start (endOf start)
            byPc.Add(start, cost), priced.Add(func, cost)

        bottomUp |> List.fold price (Map.empty, Map.empty) |> snd
