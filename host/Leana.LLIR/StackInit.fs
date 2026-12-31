namespace Leana.LLIR

open System.Numerics

/// Definite initialization of stack slots, byte by byte: no load may see a byte that some path
/// leaves unwritten.
module internal StackInit =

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

    /// Stack bytes as bits. All slots share one frame of at most `Limits.MaxFrameBytes`, so a set is
    /// a few hundred bytes and any operation on it takes the same small time.
    type private ByteSet = BigInteger

    /// Where each slot's bits begin, and how many it has.
    type private Layout = Map<SlotId, struct (int * int)>

    /// What code does to the set of written bytes: forget some, then add some.
    type private Change = { Forgotten: ByteSet; Added: ByteSet }

    /// A slot no region points into has no bytes to track.
    let private layoutOf (facts: FunctionFacts) : Layout =
        let window (valueType: ValueType) =
            match valueType with
            | Region { Window = ValueSome window; Length = length } -> Some(window.Slot, int (window.Start + length))
            | Region { Window = ValueNone }
            | Scalar _
            | StackToken _
            | CuToken -> None

        facts.Types
        |> Map.values
        |> Seq.choose window
        |> Seq.groupBy fst
        |> Seq.mapFold
            (fun start (slot, windows) ->
                let size = windows |> Seq.map snd |> Seq.max
                (slot, struct (start, size)), start + size)
            0
        |> fst
        |> Map.ofSeq

    let private bits (first: int) (count: int) : ByteSet = ((BigInteger.One <<< count) - BigInteger.One) <<< first

    let private bytesOf (layout: Layout) (span: Span) : ByteSet =
        let struct (start, _) = layout[span.Slot]
        bits (start + int span.First) (int span.Count)

    let private apply (written: ByteSet) (change: Change) : ByteSet =
        (written - (written &&& change.Forgotten)) ||| change.Added

    let private changeOf facts (layout: Layout) (instruction: Instruction) : Change =
        match Operations.effect instruction with
        | SlotReset slot ->
            let forgotten =
                match layout.TryFind slot with
                | Some(struct (start, size)) -> bits start size
                | None -> BigInteger.Zero

            { Forgotten = forgotten
              Added = BigInteger.Zero }
        | DirectCall _
        | StaticSyscall _
        | NoEffect ->
            { Forgotten = BigInteger.Zero
              Added = writes facts instruction |> List.fold (fun set span -> set ||| bytesOf layout span) BigInteger.Zero }

    /// The change a whole block makes, so that repeating the analysis need not walk its code again.
    let private blockChange facts layout (block: Block) : Change =
        let thenDo (before: Change) (after: Change) =
            { Forgotten = before.Forgotten ||| after.Forgotten
              Added = apply before.Added after }

        block.Instructions
        |> List.map (changeOf facts layout)
        |> List.fold
            thenDo
            { Forgotten = BigInteger.Zero
              Added = BigInteger.Zero }

    /// Bytes written on every path into each block. Loops need repeating until nothing changes.
    let private solve (facts: FunctionFacts) (layout: Layout) : Map<BlockId, ByteSet> =
        let flow = facts.Flow
        let changes = flow.Order |> List.map (fun block -> block.Id, blockChange facts layout block)

        let entering (leaving: Map<BlockId, ByteSet>) (block: BlockId) : ByteSet =
            match flow.Predecessors.TryFind block with
            | None -> BigInteger.Zero
            | Some predecessors -> predecessors |> List.choose leaving.TryFind |> List.reduce (&&&)

        let step (leaving: Map<BlockId, ByteSet>) (block, change) =
            leaving.Add(block, apply (entering leaving block) change)

        let rec iterate leaving =
            let next = List.fold step leaving changes
            if next = leaving then leaving else iterate next

        let leaving = iterate Map.empty
        changes |> List.map (fun (block, _) -> block, entering leaving block) |> Map.ofList

    let check (func: FunctionId) (facts: FunctionFacts) : Result<unit, ValidationError> =
        let layout = layoutOf facts
        let entering = solve facts layout

        let isWritten written span =
            let needed = bytesOf layout span
            written &&& needed = needed

        let checkInstruction block written instruction =
            match reads facts instruction |> List.tryFind (isWritten written >> not) with
            | Some span -> Error(Violation.at (Location.inBlock func block) (UninitializedStackRead span.Slot))
            | None -> Ok(apply written (changeOf facts layout instruction))

        facts.Flow.Order
        |> Results.iter (fun block ->
            Results.fold (checkInstruction block.Id) entering[block.Id] block.Instructions
            |> Result.map ignore)
