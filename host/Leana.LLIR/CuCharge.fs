namespace Leana.LLIR

/// What a block deducts from the CuToken.
///
/// `syscallCost` is exact and the validator insists on it. `estimate` is for producers: a ceiling
/// on what a baseline backend emits, including spill traffic. It is never trusted. The sBPF backend
/// refuses a block whose emitted code costs more than its declared charge.
module CuCharge =

    /// Compute, copy, reload two operands, narrow the result, store it back.
    [<Literal>]
    let private ScalarInstructionCeiling = 8UL

    /// As above, plus forming an address that does not fit the 16-bit offset field.
    [<Literal>]
    let private MemoryInstructionCeiling = 10UL

    /// Moving one value between registers or frame slots, with a share of any cycle breaking.
    [<Literal>]
    let private MoveCeiling = 4UL

    /// The call itself, the callee's exit, and saving up to two results.
    [<Literal>]
    let private CallCeiling = 4UL

    /// A comparison with two reloads, its jump, and the jumps that end each edge.
    [<Literal>]
    let private TerminatorCeiling = 6UL

    /// Pointer, pointer, length and result slot.
    [<Literal>]
    let private BulkArguments = 4UL

    /// The byte length that decides what a syscall costs: its sized region, or nothing.
    let sizedLength (types: Map<ValueId, ValueType>) (call: SyscallOperation) : uint32 =
        let parameters = Syscalls.contract call.Syscall |> ValueOption.defaultValue []

        List.zip parameters call.Arguments
        |> List.sumBy (fun (parameter, argument) ->
            match parameter, argument with
            | Syscalls.SizedRegion _, Value region ->
                match types[region] with
                | Region regionType -> regionType.Length
                | Scalar _
                | StackToken _
                | CuToken -> 0u
            | (Syscalls.SizedRegion _ | Syscalls.FixedRegion _ | Syscalls.ScalarArgument), _ -> 0u)

    let private syscallCostOf types (instruction: Instruction) : uint64 =
        let cost (syscall, length) =
            Syscalls.worstCaseCost syscall length |> ValueOption.defaultValue 0UL

        match Operations.effect instruction with
        | StaticSyscall call -> cost (call.Syscall, sizedLength types call)
        | DirectCall _
        | SlotReset _
        | NoEffect -> Operations.impliedSyscall instruction |> ValueOption.map cost |> ValueOption.defaultValue 0UL

    /// The metered cost of the syscalls a block makes, beyond the instructions that make them.
    let syscallCost (types: Map<ValueId, ValueType>) (block: Block) : uint64 =
        block.Instructions |> List.sumBy (syscallCostOf types)

    let private instructionCeiling (instruction: Instruction) : uint64 =
        match instruction with
        | Binary _
        | Unary _
        | ByteSwap _
        | ZeroExtend _
        | Truncate _ -> ScalarInstructionCeiling
        | RegionLoad _
        | RegionStore _
        | RegionFromRodata _ -> MemoryInstructionCeiling
        | RegionSplit _
        | RegionJoin _
        | RegionDowngrade _
        | RodataRelease _
        | StackAlloc _
        | StackAsRegion _
        | StackFree _ -> 0UL
        | MemCopyDisjoint _
        | MemSet _
        | MemCompare _ -> CallCeiling + BulkArguments * MoveCeiling
        | CallDirect call -> CallCeiling + uint64 call.Arguments.Length * MoveCeiling
        // A sized region takes two registers.
        | SyscallStatic call -> CallCeiling + 2UL * uint64 call.Arguments.Length * MoveCeiling
        | ExternCCall call -> CallCeiling + uint64 call.Arguments.Length * MoveCeiling

    let private terminatorCeiling (terminator: Terminator) : uint64 =
        let moved =
            match terminator with
            | Return(values, _) -> uint64 values.Length
            | Branch _
            | BranchIf _
            | BranchLoopBack _
            | TrapAbort _ -> Operations.edges terminator |> List.sumBy (fun edge -> uint64 edge.Arguments.Length)

        TerminatorCeiling + moved * MoveCeiling

    /// `entryMoves` is the number of parameters the function's prologue moves into place.
    let estimate (types: Map<ValueId, ValueType>) (entryMoves: int) (block: Block) : uint64 =
        syscallCost types block
        + List.sumBy instructionCeiling block.Instructions
        + terminatorCeiling block.Terminator
        + uint64 entryMoves * MoveCeiling
