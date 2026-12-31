namespace Leana.LLIR

/// Definite initialization of stack slots, byte by byte: no load may see a byte that some path
/// leaves unwritten.
module internal StackInit =

    /// The stack bytes known to be written, as (slot, byte offset in slot).
    type private Written = Set<struct (SlotId * uint32)>

    /// Bytes of one slot: first offset and count.
    type private Span =
        { Slot: SlotId
          First: uint32
          Count: uint32 }

    let private spanOf (facts: FunctionFacts) region (offset: uint32) (count: uint32) : Span list =
        match facts.Types[region] with
        | Region { Window = ValueSome window } ->
            [ { Slot = window.Slot
                First = window.Start + offset
                Count = count } ]
        | Region { Window = ValueNone }
        | Scalar _
        | StackToken _
        | CuToken -> []

    let private wholeRegion facts region : Span list =
        match facts.Types[region] with
        | Region regionType -> spanOf facts region 0u regionType.Length
        | Scalar _
        | StackToken _
        | CuToken -> []

    let private bytesOf (span: Span) : struct (SlotId * uint32) seq =
        Seq.init (int span.Count) (fun index -> struct (span.Slot, span.First + uint32 index))

    /// The regions a syscall reads or fills, with how many bytes of each.
    let private syscallSpans facts (call: SyscallOperation) needed : Span list =
        let parameters = Syscalls.contract call.Syscall |> ValueOption.defaultValue []

        List.zip parameters call.Arguments
        |> List.collect (fun (parameter, argument) ->
            match parameter, argument with
            | Syscalls.SizedRegion(permission, _), Value region when permission = needed -> wholeRegion facts region
            | Syscalls.FixedRegion(permission, length, _), Value region when permission = needed ->
                spanOf facts region 0u length
            | (Syscalls.SizedRegion _ | Syscalls.FixedRegion _ | Syscalls.ScalarArgument), _ -> [])

    let private reads facts (instruction: Instruction) : Span list =
        match instruction with
        | RegionLoad load ->
            match load.Offset with
            | Literal offset -> spanOf facts load.Region (uint32 offset) (Widths.bytes load.Width)
            | Value _ -> wholeRegion facts load.Region
        | MemCopyDisjoint copy -> spanOf facts copy.Source 0u copy.Length
        | MemCompare compare -> spanOf facts compare.Left 0u compare.Length @ spanOf facts compare.Right 0u compare.Length
        | SyscallStatic call -> syscallSpans facts call ReadOnly
        | Binary _
        | Unary _
        | ByteSwap _
        | ZeroExtend _
        | Truncate _
        | RegionStore _
        | RegionSplit _
        | RegionJoin _
        | RegionDowngrade _
        | RegionFromRodata _
        | RodataRelease _
        | StackAlloc _
        | StackAsRegion _
        | StackFree _
        | MemSet _
        | CallDirect _
        | ExternCCall _ -> []

    /// Only writes that certainly happen count, so a store at a computed offset adds nothing.
    let private writes facts (instruction: Instruction) : Span list =
        match instruction with
        | RegionStore store ->
            match store.Offset with
            | Literal offset -> spanOf facts store.Region (uint32 offset) (Widths.bytes store.Width)
            | Value _ -> []
        | MemCopyDisjoint copy -> spanOf facts copy.Destination 0u copy.Length
        | MemSet fill -> spanOf facts fill.Destination 0u fill.Length
        | SyscallStatic({ Syscall = SolGetClockSysvar | SolGetRentSysvar } as call) ->
            syscallSpans facts call ReadWrite
        | SyscallStatic _
        | Binary _
        | Unary _
        | ByteSwap _
        | ZeroExtend _
        | Truncate _
        | RegionLoad _
        | RegionSplit _
        | RegionJoin _
        | RegionDowngrade _
        | RegionFromRodata _
        | RodataRelease _
        | StackAlloc _
        | StackAsRegion _
        | StackFree _
        | MemCompare _
        | CallDirect _
        | ExternCCall _ -> []

    let private transfer facts (written: Written) (instruction: Instruction) : Written =
        match Operations.effect instruction with
        | SlotReset slot -> written |> Set.filter (fun struct (owner, _) -> owner <> slot)
        | DirectCall _
        | StaticSyscall _
        | NoEffect -> writes facts instruction |> Seq.collect bytesOf |> Set.ofSeq |> Set.union written

    /// Bytes written on every path into each block. Loops need repeating until nothing changes.
    let private solve (facts: FunctionFacts) : Map<BlockId, Written> =
        let flow = facts.Flow

        let entering (leaving: Map<BlockId, Written>) (block: Block) : Written =
            match flow.Predecessors.TryFind block.Id with
            | None -> Set.empty
            | Some predecessors -> predecessors |> List.choose leaving.TryFind |> Set.intersectMany

        let rec iterate leaving =
            let next =
                flow.Order
                |> List.fold
                    (fun (leaving: Map<BlockId, Written>) block ->
                        let after = List.fold (transfer facts) (entering leaving block) block.Instructions
                        leaving.Add(block.Id, after))
                    leaving

            if next = leaving then leaving else iterate next

        let leaving = iterate Map.empty
        flow.Order |> List.map (fun block -> block.Id, entering leaving block) |> Map.ofList

    let check (func: FunctionId) (facts: FunctionFacts) : Result<unit, ValidationError> =
        let entering = solve facts

        let checkInstruction block written instruction =
            let missing =
                reads facts instruction
                |> List.tryFind (fun span -> bytesOf span |> Seq.exists (fun byte -> not (Set.contains byte written)))

            match missing with
            | Some span -> Error(Violation.at (Location.inBlock func block) (UninitializedStackRead span.Slot))
            | None -> Ok(transfer facts written instruction)

        facts.Flow.Order
        |> Results.iter (fun block ->
            Results.fold (checkInstruction block.Id) entering[block.Id] block.Instructions
            |> Result.map ignore)
