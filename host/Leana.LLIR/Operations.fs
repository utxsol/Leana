namespace Leana.LLIR

/// What an instruction does beyond computing its results from its operands.
type Effect =
    | DirectCall of callee: FunctionId
    | StaticSyscall of call: SyscallOperation
    | SlotReset of slot: SlotId
    | NoEffect

/// Which values each construct defines and uses.
module Operations =

    let private valuesOf (operands: Operand list) : ValueId list =
        operands
        |> List.choose (fun operand ->
            match operand with
            | Value value -> Some value
            | Literal _ -> None)

    let definitions (instruction: Instruction) : ValueId list =
        match instruction with
        | Binary(result, _, _, _, _)
        | Unary(result, _, _, _)
        | ByteSwap(result, _, _)
        | ZeroExtend(result, _)
        | Truncate(result, _, _)
        | RegionDowngrade(result, _)
        | StackAlloc(result, _)
        | StackAsRegion(result, _) -> [ result ]
        | RegionLoad load -> [ load.Result; load.RegionOut ]
        | RegionStore store -> [ store.RegionOut ]
        | RegionSplit split -> [ split.Low; split.High ]
        | RegionJoin join -> [ join.Joined ]
        | RegionFromRodata view -> [ view.Region ]
        | RodataRelease _
        | StackFree _ -> []
        | MemCopyDisjoint copy -> [ copy.DestinationOut; copy.SourceOut; copy.Cu.Returned ]
        | MemSet fill -> [ fill.DestinationOut; fill.Cu.Returned ]
        | MemCompare compare -> [ compare.Result; compare.LeftOut; compare.RightOut; compare.Cu.Returned ]
        | CallDirect call -> call.Results @ [ call.Cu.Returned ]
        | SyscallStatic call -> call.Result :: call.RegionsOut @ [ call.Cu.Returned ]
        | ExternCCall call -> [ call.Result; call.Cu.Returned ]

    /// Every value read or consumed, in operand order.
    let uses (instruction: Instruction) : ValueId list =
        match instruction with
        | Binary(_, _, _, left, right) -> valuesOf [ left; right ]
        | Unary(_, _, _, source)
        | ByteSwap(_, _, source) -> valuesOf [ source ]
        | ZeroExtend(_, source)
        | Truncate(_, _, source)
        | RegionDowngrade(_, source)
        | RodataRelease source
        | StackAsRegion(_, source)
        | StackFree source -> [ source ]
        | RegionLoad load -> load.Region :: valuesOf [ load.Offset ]
        | RegionStore store -> store.Region :: valuesOf [ store.Offset; store.Source ]
        | RegionSplit split -> [ split.Region ]
        | RegionJoin join -> [ join.Low; join.High ]
        | RegionFromRodata _
        | StackAlloc _ -> []
        | MemCopyDisjoint copy -> [ copy.Destination; copy.Source; copy.Cu.Taken ]
        | MemSet fill -> fill.Destination :: valuesOf [ fill.Fill ] @ [ fill.Cu.Taken ]
        | MemCompare compare -> [ compare.Left; compare.Right; compare.Cu.Taken ]
        | CallDirect call -> valuesOf call.Arguments @ [ call.Cu.Taken ]
        | SyscallStatic call -> valuesOf call.Arguments @ [ call.Cu.Taken ]
        | ExternCCall call -> valuesOf call.Arguments @ [ call.Cu.Taken ]

    let edges (terminator: Terminator) : Edge list =
        match terminator with
        | Branch edge -> [ edge ]
        | BranchIf(_, whenTrue, whenFalse) -> [ whenTrue; whenFalse ]
        | BranchLoopBack loop -> [ loop.Header; loop.Exit ]
        | Return _
        | TrapAbort _ -> []

    let private conditionUses (condition: Condition) : ValueId list =
        valuesOf [ condition.Left; condition.Right ]

    let terminatorUses (terminator: Terminator) : ValueId list =
        let edgeUses = edges terminator |> List.collect (fun edge -> valuesOf edge.Arguments)

        match terminator with
        | Branch _
        | TrapAbort _ -> edgeUses
        | BranchIf(condition, _, _) -> conditionUses condition @ edgeUses
        | BranchLoopBack loop -> conditionUses loop.Condition @ edgeUses
        | Return(values, cu) -> valuesOf values @ [ cu ]

    let effect (instruction: Instruction) : Effect =
        match instruction with
        | CallDirect call -> DirectCall call.Callee
        | SyscallStatic call -> StaticSyscall call
        | StackAlloc(_, slot) -> SlotReset slot
        | Binary _
        | Unary _
        | ByteSwap _
        | ZeroExtend _
        | Truncate _
        | RegionLoad _
        | RegionStore _
        | RegionSplit _
        | RegionJoin _
        | RegionDowngrade _
        | RegionFromRodata _
        | RodataRelease _
        | StackAsRegion _
        | StackFree _
        | MemCopyDisjoint _
        | MemSet _
        | MemCompare _
        | ExternCCall _ -> NoEffect

    /// The syscall a bulk memory operation lowers to on sBPF, if it is one.
    let impliedSyscall (instruction: Instruction) : (Syscall * uint32) voption =
        match instruction with
        | MemCopyDisjoint copy -> ValueSome(SolMemcpy, copy.Length)
        | MemSet fill -> ValueSome(SolMemset, fill.Length)
        | MemCompare compare -> ValueSome(SolMemcmp, compare.Length)
        | Binary _
        | Unary _
        | ByteSwap _
        | ZeroExtend _
        | Truncate _
        | RegionLoad _
        | RegionStore _
        | RegionSplit _
        | RegionJoin _
        | RegionDowngrade _
        | RegionFromRodata _
        | RodataRelease _
        | StackAlloc _
        | StackAsRegion _
        | StackFree _
        | CallDirect _
        | SyscallStatic _
        | ExternCCall _ -> ValueNone

module Widths =
    let bytes (width: ScalarWidth) : uint32 =
        match width with
        | Bits8 -> 1u
        | Bits16 -> 2u
        | Bits32 -> 4u
        | Bits64 -> 8u

    let bits (width: ScalarWidth) : int = int (bytes width) * 8

    let maxValue (width: ScalarWidth) : uint64 =
        System.UInt64.MaxValue >>> (64 - bits width)

    let ofAlu (width: AluWidth) : ScalarWidth =
        match width with
        | Alu32 -> Bits32
        | Alu64 -> Bits64

    let ofSwap (width: SwapWidth) : ScalarWidth =
        match width with
        | Swap16 -> Bits16
        | Swap32 -> Bits32
        | Swap64 -> Bits64
