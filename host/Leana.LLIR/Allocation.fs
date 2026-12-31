namespace Leana.LLIR

/// The registers a backend offers to SSA values. Scratch registers are not listed.
type RegisterFile<'Reg> =
    { /// Overwritten by any instruction the backend says clobbers registers.
      Volatile: 'Reg list
      Preserved: 'Reg list }

/// Where a value lives for its whole life.
type Home<'Reg> =
    | InRegister of 'Reg
    /// An index into the 8-byte cells of the spill area.
    | Spilled of int

type Allocation<'Reg when 'Reg: comparison> =
    { Homes: Map<ValueId, Home<'Reg>>
      SpillCells: int }

/// Linear-scan register allocation over whole-life intervals.
///
/// Only scalars and region base addresses need a home. Tokens, stack-slot regions and regions
/// derived from another region by a constant offset have no runtime value of their own.
module Allocation =

    type private Interval =
        { Value: ValueId; Start: int; End: int }

    type private Placed =
        { Block: Block
          Start: int
          Instructions: (int * Instruction) list
          End: int }

    /// The value whose register holds what `value` needs at run time, if any.
    let carrier (facts: FunctionFacts) (value: ValueId) : ValueId voption =
        match facts.Types[value] with
        | Scalar _ -> ValueSome value
        | Region _ ->
            match facts.Addresses[value] with
            | Based(root, _) -> ValueSome root
            | OnStack _ -> ValueNone
        | StackToken _
        | CuToken -> ValueNone

    let private isRuntimeOperation (instruction: Instruction) : bool =
        match instruction with
        | RegionSplit _
        | RegionJoin _
        | RegionDowngrade _
        | RodataRelease _
        | StackAlloc _
        | StackAsRegion _
        | StackFree _ -> false
        | Binary _
        | Unary _
        | ByteSwap _
        | ZeroExtend _
        | Truncate _
        | RegionLoad _
        | RegionStore _
        | RegionFromRodata _
        | MemCopyDisjoint _
        | MemSet _
        | MemCompare _
        | CallDirect _
        | SyscallStatic _
        | ExternCCall _ -> true

    let private carried facts (values: ValueId list) : ValueId list =
        values |> List.choose (carrier facts >> ValueOption.toOption)

    let private instructionUses facts instruction : ValueId list =
        if isRuntimeOperation instruction then
            carried facts (Operations.uses instruction)
        else
            []

    let private instructionDefinitions facts instruction : ValueId list =
        Operations.definitions instruction
        |> List.filter (fun value -> carrier facts value = ValueSome value)

    let private parameterDefinitions facts (block: Block) : ValueId list =
        block.Parameters
        |> List.map _.Id
        |> List.filter (fun value -> carrier facts value = ValueSome value)

    /// Values read in a block before the block defines them.
    let private upwardExposed facts (block: Block) : Set<ValueId> =
        let step instruction live =
            Set.difference live (Set.ofList (instructionDefinitions facts instruction))
            |> Set.union (Set.ofList (instructionUses facts instruction))

        let atEnd = Set.ofList (carried facts (Operations.terminatorUses block.Terminator))
        Set.difference (List.foldBack step block.Instructions atEnd) (Set.ofList (parameterDefinitions facts block))

    let private definedIn facts (block: Block) : Set<ValueId> =
        parameterDefinitions facts block
        @ List.collect (instructionDefinitions facts) block.Instructions
        |> Set.ofList

    /// Values live on entry to each block.
    let private liveIn (facts: FunctionFacts) : Map<BlockId, Set<ValueId>> =
        let backward = List.rev facts.Flow.Order

        let local =
            backward
            |> List.map (fun block -> block, upwardExposed facts block, definedIn facts block)

        let rec iterate (live: Map<BlockId, Set<ValueId>>) =
            let update (live: Map<BlockId, Set<ValueId>>) (block: Block, exposed, defined) =
                let after =
                    Operations.edges block.Terminator
                    |> List.map (fun edge -> live[edge.Target])
                    |> Set.unionMany

                live.Add(block.Id, Set.union exposed (Set.difference after defined))

            let next = List.fold update live local
            if next = live then live else iterate next

        backward |> List.map (fun block -> block.Id, Set.empty) |> Map.ofList |> iterate

    /// Numbers the code: a block's start, then its instructions, then its terminator, two apart, so
    /// that a definition can sit just after the uses of its own instruction.
    let private place (order: Block list) : Placed list =
        let placeBlock start (block: Block) =
            let instructions =
                block.Instructions |> List.mapi (fun index item -> start + 2 * (index + 1), item)

            let last = start + 2 * (instructions.Length + 1)

            { Block = block
              Start = start
              Instructions = instructions
              End = last },
            last + 2

        List.mapFold placeBlock 0 order |> fst

    let private touches facts (live: Map<BlockId, Set<ValueId>>) (placed: Placed) : (ValueId * int) list =
        let at position values = values |> List.map (fun value -> value, position)

        let liveOut =
            Operations.edges placed.Block.Terminator
            |> List.map (fun edge -> live[edge.Target])
            |> Set.unionMany

        let body =
            placed.Instructions
            |> List.collect (fun (position, instruction) ->
                at position (instructionUses facts instruction)
                @ at (position + 1) (instructionDefinitions facts instruction))

        at placed.Start (Set.toList live[placed.Block.Id])
        @ at placed.Start (parameterDefinitions facts placed.Block)
        @ body
        @ at placed.End (carried facts (Operations.terminatorUses placed.Block.Terminator))
        @ at placed.End (Set.toList liveOut)

    let private intervals facts (placed: Placed list) : Interval list =
        placed
        |> List.collect (touches facts (liveIn facts))
        |> List.groupBy fst
        |> List.map (fun (value, positions) ->
            { Value = value
              Start = positions |> List.map snd |> List.min
              End = positions |> List.map snd |> List.max })
        |> List.sortBy (fun interval -> interval.Start, interval.Value)

    /// Gives each interval the lowest cell that is free for its whole life.
    let private colorCells (items: Interval list) : Map<ValueId, int> * int =
        let assign (cells: Map<ValueId, int>, active: (int * int) list, count: int) (interval: Interval) =
            let active = active |> List.filter (fun (finish, _) -> finish >= interval.Start)
            let taken = active |> List.map snd |> Set.ofList
            let cell = Seq.initInfinite id |> Seq.find (fun cell -> not (taken.Contains cell))
            cells.Add(interval.Value, cell), (interval.End, cell) :: active, max count (cell + 1)

        let cells, _, count = List.fold assign (Map.empty, [], 0) items
        cells, count

    type private Scan<'Reg> =
        { Active: (Interval * 'Reg) list
          Spills: Interval list
          Registers: (ValueId * 'Reg) list }

    let private scanStep (allowed: Interval -> 'Reg list) (scan: Scan<'Reg>) (interval: Interval) =
        let active = scan.Active |> List.filter (fun (other, _) -> other.End >= interval.Start)
        let usable = allowed interval
        let taken = active |> List.map snd

        let hold register active =
            { scan with
                Active = (interval, register) :: active }

        match usable |> List.tryFind (fun register -> not (List.contains register taken)) with
        | Some register -> hold register active
        | None ->
            let rivals =
                active
                |> List.filter (fun (other, register) -> List.contains register usable && other.End > interval.End)

            match rivals with
            | [] ->
                { scan with
                    Active = active
                    Spills = interval :: scan.Spills }
            | _ ->
                let victim, register = rivals |> List.maxBy (fun (other, _) -> other.End)
                let remaining = active |> List.filter (fun (other, _) -> other.Value <> victim.Value)

                { hold register remaining with
                    Spills = victim :: scan.Spills }

    /// Records the register an interval got, so it is not lost when it leaves the active list.
    let private scanAll allowed (items: Interval list) : Map<ValueId, 'Reg> * Interval list =
        let step scan interval =
            let next = scanStep allowed scan interval

            let granted =
                next.Active
                |> List.filter (fun (other, _) -> other.Value = interval.Value)
                |> List.map (fun (other, register) -> other.Value, register)

            { next with
                Registers = granted @ scan.Registers }

        let start =
            { Active = []
              Spills = []
              Registers = [] }

        let final = List.fold step start items
        let spilled = final.Spills |> List.map _.Value |> Set.ofList
        let kept = final.Registers |> List.filter (fun (value, _) -> not (spilled.Contains value))
        Map.ofList kept, List.sortBy _.Start final.Spills

    /// How many values are ever live at once, which bounds the spill cells any backend needs.
    let peakPressure (facts: FunctionFacts) : int =
        place facts.Flow.Order |> intervals facts |> colorCells |> snd

    let allocate (file: RegisterFile<'Reg>) (clobbers: Instruction -> bool) (facts: FunctionFacts) : Allocation<'Reg> =
        let placed = place facts.Flow.Order

        let clobberPositions =
            placed
            |> List.collect _.Instructions
            |> List.filter (snd >> clobbers)
            |> List.map fst

        let allowed (interval: Interval) =
            let crosses =
                clobberPositions
                |> List.exists (fun position -> interval.Start < position && position < interval.End)

            if crosses then file.Preserved else file.Volatile @ file.Preserved

        let registers, spills = intervals facts placed |> scanAll allowed
        let cells, count = colorCells spills
        let inRegisters = registers |> Map.toList |> List.map (fun (value, reg) -> value, InRegister reg)
        let inCells = cells |> Map.toList |> List.map (fun (value, cell) -> value, Spilled cell)

        { Homes = Map.ofList (inRegisters @ inCells)
          SpillCells = count }
