namespace Leana.LLIR

/// Where a region starts. Splits and joins only move the constant part, so they cost nothing.
type Address =
    | Based of root: ValueId * delta: uint32
    | OnStack of SlotWindow

type FunctionFacts =
    { Flow: ControlFlow
      Types: Map<ValueId, ValueType>
      Addresses: Map<ValueId, Address> }

/// SSA dominance, operand types, region bounds and exact linear token conservation.
module internal Typing =

    type private Context =
        { Module: Module
          Summaries: Summaries
          /// Loop parameters whose origin the loop does not preserve.
          Varying: Set<ValueId>
          Function: Function
          /// Where each parameter of a block other than the entry block is.
          Merged: Map<ValueId, MergedParameter>
          Ranges: Ranges
          AllValues: Set<ValueId>
          Block: BlockId }

    [<NoEquality; NoComparison>]
    type private State =
        { Types: Map<ValueId, ValueType>
          Homes: Map<ValueId, BlockId>
          Addresses: Map<ValueId, Address>
          /// Parameters and call results known to point into an older region. This is apart from
          /// `Addresses`: backends never see it, and each of these values holds its own pointer.
          Anchors: Map<ValueId, Origin>
          /// Parameters and results that could have lain in an older region, but were not shown to.
          Losses: Map<ValueId, PlaceLoss>
          /// Claims that accepted joins rest on, latest first.
          Demands: Demand list
          /// Linear values of the current block that have not been consumed yet.
          Live: Set<ValueId> }

    let private failAt context value violation : ValidationError =
        Violation.at (Location.atValue context.Function.Id context.Block value) violation

    let private failHere context violation : ValidationError =
        Violation.at (Location.inBlock context.Function.Id context.Block) violation

    let private isLinear (valueType: ValueType) : bool =
        match valueType with
        | Scalar _ -> false
        | Region _
        | StackToken _
        | CuToken -> true

    let private define context value valueType state : State =
        { state with
            Types = state.Types.Add(value, valueType)
            Homes = state.Homes.Add(value, context.Block)
            Live = if isLinear valueType then state.Live.Add value else state.Live }

    let private defineRegion context value region address state : State =
        let state = define context value (Region region) state

        { state with
            Addresses = state.Addresses.Add(value, address) }

    let private lookup context state value : Result<ValueType, ValidationError> =
        match state.Types.TryFind value with
        | Some valueType when ControlFlow.dominates context.Ranges.Flow state.Homes[value] context.Block -> Ok valueType
        | None when not (context.AllValues.Contains value) -> Error(failAt context value UndefinedValue)
        | Some _
        | None -> Error(failAt context value DefinitionDoesNotDominateUse)

    /// Uses up one linear value of the current block.
    let private consume context value state : Result<ValueType * State, ValidationError> =
        result {
            let! valueType = lookup context state value
            do! Results.require (state.Homes[value] = context.Block) (failAt context value LinearValueCaptured)
            do! Results.require (state.Live.Contains value) (failAt context value LinearValueReused)

            return
                valueType,
                { state with
                    Live = state.Live.Remove value }
        }

    let private consumeRegion context value state : Result<RegionType * State, ValidationError> =
        result {
            let! valueType = lookup context state value

            match valueType with
            | Region region ->
                let! _, state = consume context value state
                return region, state
            | Scalar _
            | StackToken _
            | CuToken -> return! Error(failAt context value (ExpectedRegion valueType))
        }

    let private consumeExactly context value expected state : Result<State, ValidationError> =
        result {
            let! actual = lookup context state value
            do! Results.require (actual = expected) (failAt context value (TypeMismatch(expected, actual)))

            if isLinear expected then
                let! _, state = consume context value state
                return state
            else
                return state
        }

    /// Checks an operand against the type its position requires, consuming it if it is linear.
    let private take context expected operand state : Result<State, ValidationError> =
        match operand, expected with
        | Value value, _ -> consumeExactly context value expected state
        | Literal literal, Scalar width ->
            Results.require (literal <= Widths.maxValue width) (failHere context (LiteralTooWide(literal, width)))
            |> Result.map (fun () -> state)
        | Literal _, (Region _ | StackToken _ | CuToken) -> Error(failHere context (NotALiteralType expected))

    let private takeAll context (expected: ValueType list) (operands: Operand list) state =
        List.zip expected operands
        |> Results.fold (fun state (valueType, operand) -> take context valueType operand state) state

    let private threadCu context (cu: CuThread) state : Result<State, ValidationError> =
        consumeExactly context cu.Taken CuToken state
        |> Result.map (define context cu.Returned CuToken)

    let private requireWritable context value (region: RegionType) : Result<unit, ValidationError> =
        Results.require (region.Permission = ReadWrite) (failAt context value (PermissionDenied ReadWrite))

    let private scalarWidth context state value : Result<ScalarWidth, ValidationError> =
        result {
            let! valueType = lookup context state value

            match valueType with
            | Scalar width -> return width
            | Region _
            | StackToken _
            | CuToken -> return! Error(failAt context value (ExpectedScalar valueType))
        }

    // ---- Origins ----

    /// Where a region is known to lie. Every address is a fixed distance from a stack window or
    /// from a value that holds its own pointer, and only the latter can have an older origin.
    let private originOf (state: State) (value: ValueId) : Origin =
        match state.Addresses[value] with
        | OnStack window -> InSlot(window.Slot, int64 window.Start)
        | Based(root, delta) ->
            let anchor = state.Anchors.TryFind root |> Option.defaultValue (Provenance.own root)
            Provenance.advance anchor (int64 delta)

    /// `ValueNone` for an operand that is not a region.
    let private operandOrigin (state: State) (operand: Operand) : Origin voption =
        match operand with
        | Value value when state.Addresses.ContainsKey value -> ValueSome(originOf state value)
        | Value _
        | Literal _ -> ValueNone

    let private anchor (known: (ValueId * Origin) list) (state: State) : State =
        { state with
            Anchors = known |> List.fold (fun anchors (value, origin) -> anchors.Add(value, origin)) state.Anchors }

    let private lose (loss: PlaceLoss) (values: ValueId list) (state: State) : State =
        { state with
            Losses = values |> List.fold (fun losses value -> losses.Add(value, loss)) state.Losses }

    /// Gives each region parameter the origin its forward edges agree on, or records why it has
    /// none.
    let private enter (context: Context) (block: Block) (state: State) : State =
        let place (placed: State) (parameter, found: Origin voption) =
            match found with
            | ValueNone -> lose (AtMerge block.Id) [ parameter ] placed
            | ValueSome _ when context.Varying.Contains parameter -> lose (AtLoop block.Id) [ parameter ] placed
            | ValueSome origin -> anchor [ parameter, origin ] placed

        Provenance.entering (operandOrigin state) context.Ranges.Flow block
        |> List.fold place state

    /// Region results lie where the callee's summary puts them, and nowhere known otherwise. Only
    /// the roots of regions are ever looked up, so it does no harm to record scalars as well.
    let private placeResults (context: Context) (before: State) (call: CallOperation) (state: State) : State =
        let summary = context.Summaries[call.Callee]
        let known = Provenance.returning (operandOrigin before) summary call
        let placed = known |> List.map fst |> Set.ofList
        let unplaced = call.Results |> List.filter (placed.Contains >> not)
        state |> anchor known |> lose (AtCall call.Callee) unplaced

    // ---- Scalar instructions ----

    let private typeBinary context state (result', width, operator, left, right) =
        let valueType = Scalar(Widths.ofAlu width)

        // A shift count is masked to the width, so any 64-bit count is meaningful as a literal.
        let checkRight =
            match operator, right with
            | (Shl | LShr | AShr), Literal _ -> Ok
            | (UDivNz | URemNz), _ ->
                fun state ->
                    let safe = Ranges.isNonZero context.Ranges context.Block right

                    Results.require safe (failAt context result' DivisorMayBeZero)
                    |> Result.bind (fun () -> take context valueType right state)
            | (Shl | LShr | AShr | Add | Sub | Mul | And | Or | Xor), _ -> take context valueType right

        take context valueType left state
        |> Result.bind checkRight
        |> Result.map (define context result' valueType)

    let private typeZeroExtend context state (result', source) =
        result {
            let! width = scalarWidth context state source
            do! Results.require (width <> Bits64) (failAt context result' NotAWideningOrNarrowing)
            return define context result' (Scalar Bits64) state
        }

    let private typeTruncate context state (result', target, source) =
        result {
            let! width = scalarWidth context state source
            let narrows = width = Bits64 && target <> Bits64
            do! Results.require narrows (failAt context result' NotAWideningOrNarrowing)
            return define context result' (Scalar target) state
        }

    // ---- Region instructions ----

    let private checkAccess context (region: RegionType) (value: ValueId) offset width : Result<unit, ValidationError> =
        let inBounds =
            Ranges.isInBounds context.Ranges context.Block offset (Widths.bytes width) region.Length

        Results.require inBounds (failAt context value (AccessOutOfBounds region.Length))

    let private typeLoad context state (load: LoadOperation) =
        result {
            let! region, consumed = consumeRegion context load.Region state
            let! consumed = take context (Scalar Bits32) load.Offset consumed
            do! checkAccess context region load.Region load.Offset load.Width

            return
                consumed
                |> define context load.Result (Scalar load.Width)
                |> defineRegion context load.RegionOut region state.Addresses[load.Region]
        }

    let private typeStore context state (store: StoreOperation) =
        result {
            let! region, consumed = consumeRegion context store.Region state
            do! requireWritable context store.Region region
            let! consumed = takeAll context [ Scalar Bits32; Scalar store.Width ] [ store.Offset; store.Source ] consumed
            do! checkAccess context region store.Region store.Offset store.Width
            return defineRegion context store.RegionOut region state.Addresses[store.Region] consumed
        }

    let rec private gcd (left: uint32) (right: uint32) : uint32 =
        if right = 0u then left else gcd right (left % right)

    let private advance (address: Address) (bytes: uint32) : Address =
        match address with
        | Based(root, delta) -> Based(root, delta + bytes)
        | OnStack window ->
            OnStack
                { window with
                    Start = window.Start + bytes }

    let private windowOf (address: Address) : SlotWindow voption =
        match address with
        | Based _ -> ValueNone
        | OnStack window -> ValueSome window

    let private typeSplit context state (split: SplitOperation) =
        result {
            let! region, consumed = consumeRegion context split.Region state
            let inside = split.At <= region.Length
            do! Results.require inside (failAt context split.Region (SplitOutOfBounds region.Length))
            let lowAddress = state.Addresses[split.Region]
            let highAddress = advance lowAddress split.At

            let low = { region with RegionType.Length = split.At }

            let high =
                { (region: RegionType) with
                    Length = region.Length - split.At
                    Align = gcd region.Align split.At
                    Window = windowOf highAddress }

            return
                consumed
                |> defineRegion context split.Low low lowAddress
                |> defineRegion context split.High high highAddress
        }

    let private misplaced (low: Extent) (high: Extent) : JoinCause =
        let lowEnd = low.Offset + int64 low.Length

        let misplacement =
            if high.Offset > lowEnd then Gap
            elif high.Offset + int64 high.Length <= low.Offset then WrongOrder
            else Overlap

        Misplaced(misplacement, low, high)

    /// Why two regions that nothing relates cannot be joined.
    let private unrelated (state: State) (low: Origin) (high: Origin) : JoinCause =
        let lossOf origin =
            match origin with
            | Within(root, _) -> state.Losses.TryFind root
            | InSlot _ -> None

        match lossOf low, lossOf high with
        | Some loss, _ -> PlaceLost(LowPart, loss)
        | None, Some loss -> PlaceLost(HighPart, loss)
        | None, None -> Unrelated

    /// Requires that the high part starts where the low one ends, now or by a claim that is shown
    /// once every block is typed.
    let private requireNeighbours context state (join: JoinOperation) (lowLength: uint32) (highLength: uint32) =
        let low, high = originOf state join.Low, originOf state join.High
        let refuse cause = failAt context join.High (JoinNotAdjacent(join.Low, join.High, cause))

        match Adjacency.relate context.Merged low high (int64 lowLength) with
        | Holds -> Ok state
        | Rests claim ->
            Ok
                { state with
                    Demands = { Claim = claim; Error = refuse } :: state.Demands }
        | Elsewhere(first, second) ->
            let lowExtent = { Offset = first; Length = lowLength }
            Error(refuse (misplaced lowExtent { Offset = second; Length = highLength }))
        | TwoBlocks(first, second) -> Error(refuse (LostAtTwoBlocks(first, second)))
        | NoRelation -> Error(refuse (unrelated state low high))

    let private startOf (address: Address) : uint32 =
        match address with
        | Based(_, delta) -> delta
        | OnStack window -> window.Start

    let private typeJoin context state (join: JoinOperation) =
        result {
            let! low, consumed = consumeRegion context join.Low state
            let! high, consumed = consumeRegion context join.High consumed
            let samePermission = low.Permission = high.Permission

            do!
                Results.require
                    samePermission
                    (failAt context join.High (TypeMismatch(Region { high with Permission = low.Permission }, Region high)))

            let lowAddress = state.Addresses[join.Low]
            // Backends add 32-bit offsets to a pointer, so the joined region must end within them.
            // Parts joined across blocks can start far past the pointer they are counted from.
            let reach = uint64 (startOf lowAddress) + uint64 low.Length + uint64 high.Length
            let fits = reach <= uint64 System.UInt32.MaxValue
            do! Results.require fits (failAt context join.High RegionLengthOverflow)
            let! related = requireNeighbours context consumed join low.Length high.Length

            let joined =
                { (low: RegionType) with
                    Length = low.Length + high.Length }

            return defineRegion context join.Joined joined lowAddress related
        }

    let private typeDowngrade context state (result', value) =
        result {
            let! region, consumed = consumeRegion context value state
            do! requireWritable context value region

            return
                defineRegion
                    context
                    result'
                    { region with Permission = ReadOnly }
                    state.Addresses[value]
                    consumed
        }

    let private typeRodata context state (view: RodataOperation) =
        match context.Module.Rodata |> List.tryFind (fun symbol -> symbol.Id = view.Symbol) with
        | None -> Error(failAt context view.Region (UnknownRodata view.Symbol))
        | Some symbol ->
            let length = uint64 symbol.Bytes.Length
            let inside = uint64 view.Start + uint64 view.Length <= length

            let region =
                { Length = view.Length
                  Align = gcd symbol.Align view.Start
                  Permission = ReadOnly
                  Window = ValueNone }

            Results.require inside (failAt context view.Region (AccessOutOfBounds(uint32 length)))
            |> Result.map (fun () -> defineRegion context view.Region region (Based(view.Region, 0u)) state)

    let private typeRodataRelease context state value =
        result {
            let! _, consumed = consumeRegion context value state

            let isView =
                match state.Addresses[value] with
                | Based(root, _) ->
                    match context.Ranges.Definitions.TryFind root with
                    | Some(RegionFromRodata _) -> true
                    | Some _
                    | None -> false
                | OnStack _ -> false

            do! Results.require isView (failAt context value NotARodataView)
            return consumed
        }

    // ---- Stack slots ----

    let private occupies (slot: SlotId) (valueType: ValueType) : bool =
        match valueType with
        | StackToken token -> token = slot
        | Region { Window = ValueSome window } -> window.Slot = slot
        | Region { Window = ValueNone }
        | Scalar _
        | CuToken -> false

    let private findSlot context value slot : Result<StackSlot, ValidationError> =
        match context.Function.Frame.Slots |> List.tryFind (fun declared -> declared.Id = slot) with
        | Some declared -> Ok declared
        | None -> Error(failAt context value (UnknownSlot slot))

    let private typeStackAlloc context state (token, slot) =
        result {
            let! _ = findSlot context token slot
            let isOpen = state.Live |> Set.exists (fun value -> occupies slot state.Types[value])
            do! Results.require (not isOpen) (failAt context token (SlotAlreadyOpen slot))
            return define context token (StackToken slot) state
        }

    let private typeStackAsRegion context state (region, token) =
        result {
            let! tokenType, consumed = consume context token state

            match tokenType with
            | StackToken slotId ->
                let! slot = findSlot context token slotId
                let window = { Slot = slotId; Start = 0u }

                let regionType =
                    { Length = slot.Size
                      Align = slot.Align
                      Permission = ReadWrite
                      Window = ValueSome window }

                return defineRegion context region regionType (OnStack window) consumed
            | Scalar _
            | Region _
            | CuToken -> return! Error(failAt context token (TypeMismatch(StackToken(SlotId 0), tokenType)))
        }

    let private typeStackFree context state value =
        result {
            let! region, consumed = consumeRegion context value state

            match region.Window with
            | ValueNone -> return! Error(failAt context value (ExpectedRegion(Region region)))
            | ValueSome window ->
                let! slot = findSlot context value window.Slot
                let whole = window.Start = 0u && region.Length = slot.Size && region.Permission = ReadWrite
                do! Results.require whole (failAt context value (StackFreeNeedsWholeSlot slot.Id))
                return consumed
        }

    // ---- Bulk memory ----

    let private consumeSpan context value length state =
        result {
            let! region, consumed = consumeRegion context value state
            let inside = length <= region.Length
            do! Results.require inside (failAt context value (CopyLengthOutOfBounds region.Length))
            return region, consumed
        }

    let private typeCopy context state (copy: CopyOperation) =
        result {
            let! destination, consumed = consumeSpan context copy.Destination copy.Length state
            do! requireWritable context copy.Destination destination
            let! source, consumed = consumeSpan context copy.Source copy.Length consumed
            let! consumed = threadCu context copy.Cu consumed

            return
                consumed
                |> defineRegion context copy.DestinationOut destination state.Addresses[copy.Destination]
                |> defineRegion context copy.SourceOut source state.Addresses[copy.Source]
        }

    let private typeFill context state (fill: FillOperation) =
        result {
            let! destination, consumed = consumeSpan context fill.Destination fill.Length state
            do! requireWritable context fill.Destination destination
            let! consumed = take context (Scalar Bits8) fill.Fill consumed
            let! consumed = threadCu context fill.Cu consumed
            return defineRegion context fill.DestinationOut destination state.Addresses[fill.Destination] consumed
        }

    let private typeCompare context state (compare: CompareOperation) =
        result {
            let! left, consumed = consumeSpan context compare.Left compare.Length state
            let! right, consumed = consumeSpan context compare.Right compare.Length consumed
            let! consumed = threadCu context compare.Cu consumed

            return
                consumed
                |> define context compare.Result (Scalar Bits32)
                |> defineRegion context compare.LeftOut left state.Addresses[compare.Left]
                |> defineRegion context compare.RightOut right state.Addresses[compare.Right]
        }

    // ---- Calls ----

    let private defineResult context state (value, valueType) =
        match valueType with
        | Region region -> defineRegion context value region (Based(value, 0u)) state
        | Scalar _
        | StackToken _
        | CuToken -> define context value valueType state

    let private returnTypes (returns: ReturnType) : ValueType list =
        match returns with
        | Single single -> [ single ]
        | Pair(first, second) -> [ first; second ]

    let private typeCall context state (call: CallOperation) =
        match context.Module.Functions |> List.tryFind (fun func -> func.Id = call.Callee) with
        | None -> Error(failHere context (UnknownFunction call.Callee))
        | Some callee ->
            result {
                let expected, actual = callee.Parameters.Length, call.Arguments.Length
                do! Results.require (expected = actual) (failHere context (ArgumentCount(expected, actual)))
                let! consumed = takeAll context callee.Parameters call.Arguments state
                let! consumed = threadCu context call.Cu consumed
                let results = returnTypes callee.Returns
                let counts = ResultCount(results.Length, call.Results.Length)
                do! Results.require (results.Length = call.Results.Length) (failHere context counts)
                let defined = List.zip call.Results results |> List.fold (defineResult context) consumed
                return placeResults context state call defined
            }

    /// Consumes one syscall argument and returns the region it gives back, if it is one.
    let private takeSyscallArgument context (state, regions) (parameter, operand) =
        let takeRegion needed check =
            match operand with
            | Literal literal -> Error(failHere context (LiteralTooWide(literal, Bits64)))
            | Value value ->
                result {
                    let! region, consumed = consumeRegion context value state
                    do! check value region

                    if needed = ReadWrite then
                        do! requireWritable context value region

                    return consumed, (region, state.Addresses[value]) :: regions
                }

        match parameter with
        | Syscalls.ScalarArgument -> take context (Scalar Bits64) operand state |> Result.map (fun s -> s, regions)
        | Syscalls.SizedRegion(permission, maxLength) ->
            takeRegion permission (fun value region ->
                Results.require (region.Length <= maxLength) (failAt context value (AccessOutOfBounds maxLength)))
        | Syscalls.FixedRegion(permission, length, align) ->
            takeRegion permission (fun value region ->
                result {
                    do! Results.require (region.Length >= length) (failAt context value (AccessOutOfBounds region.Length))
                    do! Results.require (region.Align % align = 0u) (failAt context value (InvalidAlignment region.Align))
                    // Agave refuses sysvar buffers in the Input region; a slot is never there.
                    do! Results.require (ValueOption.isSome region.Window) (failAt context value SyscallBufferNotOnStack)
                })

    let private typeSyscall context state (call: SyscallOperation) =
        match Syscalls.contract call.Syscall with
        | ValueNone -> Error(failAt context call.Result (SyscallNotExpressible call.Syscall))
        | ValueSome parameters ->
            result {
                let expected, actual = parameters.Length, call.Arguments.Length
                do! Results.require (expected = actual) (failHere context (ArgumentCount(expected, actual)))

                let! consumed, regions =
                    List.zip parameters call.Arguments
                    |> Results.fold (takeSyscallArgument context) (state, [])

                let! consumed = threadCu context call.Cu consumed
                let counts = ResultCount(regions.Length, call.RegionsOut.Length)
                do! Results.require (regions.Length = call.RegionsOut.Length) (failHere context counts)

                return
                    List.zip call.RegionsOut (List.rev regions)
                    |> List.fold
                        (fun state (value, (region, address)) -> defineRegion context value region address state)
                        (define context call.Result (Scalar Bits64) consumed)
            }

    let private typeExternCall context state (call: ExternCallOperation) =
        result {
            let expected = call.Arguments |> List.map (fun _ -> Scalar Bits64)
            let! consumed = takeAll context expected call.Arguments state
            let! consumed = threadCu context call.Cu consumed
            return define context call.Result (Scalar Bits64) consumed
        }

    let private typeInstruction context state instruction : Result<State, ValidationError> =
        match instruction with
        | Binary(result', width, operator, left, right) ->
            typeBinary context state (result', width, operator, left, right)
        | Unary(result', width, _, source) ->
            let valueType = Scalar(Widths.ofAlu width)
            take context valueType source state |> Result.map (define context result' valueType)
        | ByteSwap(result', width, source) ->
            let valueType = Scalar(Widths.ofSwap width)
            take context valueType source state |> Result.map (define context result' valueType)
        | ZeroExtend(result', source) -> typeZeroExtend context state (result', source)
        | Truncate(result', target, source) -> typeTruncate context state (result', target, source)
        | RegionLoad load -> typeLoad context state load
        | RegionStore store -> typeStore context state store
        | RegionSplit split -> typeSplit context state split
        | RegionJoin join -> typeJoin context state join
        | RegionDowngrade(result', region) -> typeDowngrade context state (result', region)
        | RegionFromRodata view -> typeRodata context state view
        | RodataRelease region -> typeRodataRelease context state region
        | StackAlloc(token, slot) -> typeStackAlloc context state (token, slot)
        | StackAsRegion(region, token) -> typeStackAsRegion context state (region, token)
        | StackFree region -> typeStackFree context state region
        | MemCopyDisjoint copy -> typeCopy context state copy
        | MemSet fill -> typeFill context state fill
        | MemCompare compare -> typeCompare context state compare
        | CallDirect call -> typeCall context state call
        | SyscallStatic call -> typeSyscall context state call
        | ExternCCall call -> typeExternCall context state call

    // ---- Terminators ----

    let private requireAllConsumed context (state: State) : Result<unit, ValidationError> =
        state.Live
        |> Set.toList
        |> Results.iter (fun value -> Error(failAt context value LinearValueDropped))

    /// An edge must hand over every live linear value exactly once.
    let private checkEdge context state (edge: Edge) : Result<unit, ValidationError> =
        let target = context.Ranges.Flow.Blocks[edge.Target]
        let expected = target.Parameters |> List.map _.Type
        let counts = EdgeArgumentCount(expected.Length, edge.Arguments.Length)

        result {
            do! Results.require (expected.Length = edge.Arguments.Length) (failHere context counts)
            let! handedOver = takeAll context expected edge.Arguments state
            do! requireAllConsumed context handedOver
        }

    let private checkCondition context state (condition: Condition) =
        let valueType = Scalar(Widths.ofAlu condition.Width)
        takeAll context [ valueType; valueType ] [ condition.Left; condition.Right ] state

    let private checkReturn context state (values: Operand list) cu =
        let expected = returnTypes context.Function.Returns

        result {
            let counts = ResultCount(expected.Length, values.Length)
            do! Results.require (expected.Length = values.Length) (failHere context counts)
            let! state = takeAll context expected values state
            let! state = consumeExactly context cu CuToken state
            do! requireAllConsumed context state
        }

    let private checkTerminator context state terminator : Result<unit, ValidationError> =
        match terminator with
        | Branch edge -> checkEdge context state edge
        | BranchIf(condition, whenTrue, whenFalse) ->
            checkCondition context state condition
            |> Result.bind (fun state -> [ whenTrue; whenFalse ] |> Results.iter (checkEdge context state))
        | BranchLoopBack loop ->
            checkCondition context state loop.Condition
            |> Result.bind (fun state -> [ loop.Header; loop.Exit ] |> Results.iter (checkEdge context state))
        | Return(values, cu) -> checkReturn context state values cu
        // Diverging: the runtime discards everything the block still owned.
        | TrapAbort _ -> Ok()

    let private defineParameter context state (parameter: Parameter) =
        match parameter.Type with
        | Region({ Window = ValueSome window } as region) ->
            defineRegion context parameter.Id region (OnStack window) state
        | Region _
        | Scalar _
        | StackToken _
        | CuToken -> defineResult context state (parameter.Id, parameter.Type)

    let private checkBlock (context: Context) state (block: Block) : Result<State, ValidationError> =
        let context = { context with Block = block.Id }

        let entered = enter context block { state with Live = Set.empty }
        let start = block.Parameters |> List.fold (defineParameter context) entered

        result {
            let! finished = Results.fold (typeInstruction context) start block.Instructions
            do! checkTerminator context finished block.Terminator
            return finished
        }

    /// Parameters and returns are scalars or regions outside the frame, and the second half of a
    /// pair is a region (docs/LLIR.md section 2).
    let private checkSignature (func: Function) : Result<unit, ValidationError> =
        let reject valueType =
            Error(Violation.at (Location.inFunction func.Id) (NotASignatureType valueType))

        let passable valueType =
            match valueType with
            | Scalar _ -> Ok()
            | Region { Window = ValueNone; Align = align } ->
                let invalid = Violation.at (Location.inFunction func.Id) (InvalidAlignment align)
                Results.require (Limits.isAlignment align) invalid
            | Region { Window = ValueSome _ }
            | StackToken _
            | CuToken -> reject valueType

        let pairedRegion () =
            match func.Returns with
            | Pair(_, (Scalar _ as second))
            | Pair(_, (StackToken _ as second))
            | Pair(_, (CuToken as second)) -> reject second
            | Pair(_, Region _)
            | Single _ -> Ok()

        func.Parameters @ returnTypes func.Returns
        |> Results.iter passable
        |> Result.bind pairedRegion

    // ---- Loops ----

    /// How often `settle` corrects single parameters before it gives up on all of them. One is enough
    /// unless a correction uncovers another, which takes empty regions. So a function is typed at most
    /// three times.
    [<Literal>]
    let private MaxCorrections = 1

    /// Types all blocks. Each loop parameter starts with the origin its loop is entered with. That
    /// stands only if every backward edge hands the same origin back, which makes it an inductive
    /// fact. Otherwise the parameter becomes its own origin and everything derived from it is worked
    /// out again. Nothing is returned while a backward edge still disagrees.
    let rec private settle (corrections: int) (context: Context) : Result<State, ValidationError> =
        let empty =
            { Types = Map.empty
              Homes = Map.empty
              Addresses = Map.empty
              Anchors = Map.empty
              Losses = Map.empty
              Demands = []
              Live = Set.empty }

        let flow = context.Ranges.Flow

        result {
            let! final = Results.fold (checkBlock context) empty flow.Order
            let contradicted = Provenance.contradicted (operandOrigin final) final.Anchors flow

            if contradicted.IsEmpty then
                return final
            elif corrections = 0 then
                let all = Provenance.loopParameters flow |> List.map fst |> Set.ofList
                return! settle corrections { context with Varying = all }
            else
                return! settle (corrections - 1) { context with Varying = Set.union context.Varying contradicted }
        }

    let private mergedParameters (flow: ControlFlow) : Map<ValueId, MergedParameter> =
        flow.Order.Tail
        |> List.collect (fun block ->
            block.Parameters
            |> List.mapi (fun position parameter -> parameter.Id, { Block = block.Id; Position = position }))
        |> Map.ofList

    /// Returns the facts for the backends, and apart from them what callers may know of the results.
    /// `summaries` must cover every function this one calls.
    let check (llir: Module) (summaries: Summaries) (func: Function) (flow: ControlFlow) (counters: Induction list) =
        let parameters = flow.Order |> List.collect (fun block -> block.Parameters |> List.map _.Id)
        let ranges = Ranges.build flow counters

        let context =
            { Module = llir
              Summaries = summaries
              Varying = Set.empty
              Function = func
              Merged = mergedParameters flow
              Ranges = ranges
              AllValues = Set.union (Set.ofList parameters) (ranges.Definitions |> Map.keys |> Set.ofSeq)
              Block = flow.Order.Head.Id }

        result {
            do! checkSignature func
            let! final = settle MaxCorrections context
            // Only the joins of the typing that stands count, and every block has been typed, so
            // nothing is assumed about an edge that was not seen.
            do! Adjacency.discharge (operandOrigin final) context.Merged flow (List.rev final.Demands)
            let results = returnTypes func.Returns

            return
                { Flow = flow
                  Types = final.Types
                  Addresses = final.Addresses },
                Provenance.summarize (operandOrigin final) flow results.Length
        }
