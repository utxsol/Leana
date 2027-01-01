namespace Leana.LLIR

/// Where a region lies in memory, as far as the validator can work it out.
///
/// This is not an `Address`. An address says how a backend forms a pointer in one function. An
/// origin says which older region that pointer is known to point into, whoever formed it. Only the
/// check that two joined regions are neighbours reads origins. They are internal, so no backend can.
///
/// An origin always names bytes inside the region its root held: a split stays inside its source, a
/// join needs both parts counted from one root, and no block or call boundary changes a length. So
/// offsets fit in 32 bits. They are held in 64 so that adding a length to one is plain arithmetic
/// that cannot wrap.
type internal Origin =
    /// The region starts `offset` bytes after the start of the region that `root` held when it was
    /// last defined.
    | Within of root: ValueId * offset: int64
    | InSlot of slot: SlotId * start: int64

/// What a caller learns about one result of a function, worked out from the function's body.
type internal ResultOrigin =
    /// On every path the result starts this many bytes into the region passed as that argument.
    | InsideArgument of index: int * offset: int64
    /// On every path the result is a view of a constant, so it was never part of an argument.
    | ConstantView
    | UnknownOrigin

/// The results of functions that were already checked. Nothing in a module can state one.
type internal Summaries = Map<FunctionId, ResultOrigin list>

/// How origins cross block and call boundaries. Every `originOf` returns `ValueNone` for an
/// operand that is not a region. All counts must already have been checked by typing.
///
/// An origin's root is always defined in a block that dominates wherever the origin is used, so it
/// means the value that block defined when it was last entered. Instructions and calls only take
/// origins from values of their own block. A block parameter only takes one that every forward edge
/// gives it, and a path reaches a block through a forward edge before any backward one, because
/// every backward edge goes to a block that dominates its source.
module internal Provenance =

    /// The origin of a region about which nothing older is known.
    let own (value: ValueId) : Origin = Within(value, 0L)

    let advance (origin: Origin) (bytes: int64) : Origin =
        match origin with
        | Within(root, offset) -> Within(root, offset + bytes)
        | InSlot(slot, start) -> InSlot(slot, start + bytes)

    /// Where two origins start, if both are counted from the same older region.
    let startsOf (first: Origin) (second: Origin) : struct (int64 * int64) voption =
        match first, second with
        | Within(root, start), Within(other, next) when root = other -> ValueSome(struct (start, next))
        | InSlot(slot, start), InSlot(other, next) when slot = other -> ValueSome(struct (start, next))
        | Within _, Within _
        | InSlot _, InSlot _
        | Within _, InSlot _
        | InSlot _, Within _ -> ValueNone

    let private isRegion (parameter: Parameter) : bool =
        match parameter.Type with
        | Region _ -> true
        | Scalar _
        | StackToken _
        | CuToken -> false

    let private regionParameters (block: Block) : ValueId list =
        block.Parameters |> List.filter isRegion |> List.map _.Id

    let private regionArguments (block: Block) (arguments: Operand list) : Operand list =
        let keep parameter argument kept =
            if isRegion parameter then argument :: kept else kept

        List.foldBack2 keep block.Parameters arguments []

    /// What each forward, or each backward, edge into a block passes to its region parameters.
    let private passed (flow: ControlFlow) (block: Block) (backward: bool) : Operand list list =
        flow.Predecessors.TryFind block.Id
        |> Option.defaultValue []
        |> List.distinct
        |> List.filter (fun source -> ControlFlow.isBackward flow source block.Id = backward)
        |> List.collect (fun source -> Operations.edges flow.Blocks[source].Terminator)
        |> List.filter (fun edge -> edge.Target = block.Id)
        |> List.map (fun edge -> regionArguments block edge.Arguments)

    /// For each region parameter of a block, the origin that every forward edge gives it, or
    /// `ValueNone` if they differ, and the first loss that `lossOf` knows of among what they give.
    /// Empty for the entry block. Forward predecessors must have been typed, which reverse
    /// postorder ensures.
    let entering
        (originOf: Operand -> Origin voption)
        (lossOf: Origin -> PlaceLoss option)
        (flow: ControlFlow)
        (block: Block)
        : (ValueId * struct (Origin voption * PlaceLoss option)) list =
        let lossIn (given: Origin voption) =
            match given with
            | ValueSome origin -> lossOf origin
            | ValueNone -> None

        let start (argument: Operand) =
            let given = originOf argument
            struct (given, lossIn given)

        let meet struct (agreed: Origin voption, earlier: PlaceLoss option) (argument: Operand) =
            let given = originOf argument
            let kept = if agreed = given then agreed else ValueNone
            struct (kept, Option.orElseWith (fun () -> lossIn given) earlier)

        match passed flow block false with
        | [] -> []
        | first :: others ->
            let met = others |> List.fold (List.map2 meet) (List.map start first)
            List.zip (regionParameters block) met

    /// The results of a call that the callee's summary places inside one of its arguments.
    let returning
        (originOf: Operand -> Origin voption)
        (summary: ResultOrigin list)
        (call: CallOperation)
        : (ValueId * Origin) list =
        List.zip call.Results summary
        |> List.choose (fun (value, result') ->
            match result' with
            | ConstantView
            | UnknownOrigin -> None
            | InsideArgument(index, offset) ->
                match originOf call.Arguments[index] with
                | ValueSome origin -> Some(value, advance origin offset)
                | ValueNone -> None)

    /// Each region parameter that a backward edge passes to, with what those edges pass.
    let loopParameters (flow: ControlFlow) : (ValueId * Operand list) list =
        flow.Order
        |> List.collect (fun block ->
            match passed flow block true with
            | [] -> []
            | edges -> List.zip (regionParameters block) (List.transpose edges))

    /// Loop parameters with a claim that some backward edge does not hand back.
    let contradicted (originOf: Operand -> Origin voption) (claims: Map<ValueId, Origin>) flow : Set<ValueId> =
        loopParameters flow
        |> List.filter (fun (parameter, given) ->
            match claims.TryFind parameter with
            | Some claimed -> given |> List.exists (fun argument -> originOf argument <> ValueSome claimed)
            | None -> false)
        |> List.map fst
        |> Set.ofList

    /// What every return agrees on about each of `results` results. A function that never returns
    /// says nothing. A root that is no parameter and was never `lost` is a view of a constant: every
    /// other value with an origin of its own has its loss recorded.
    let summarize
        (originOf: Operand -> Origin voption)
        (lost: ValueId -> bool)
        (flow: ControlFlow)
        (results: int)
        : ResultOrigin list =
        let parameters = flow.Order.Head.Parameters

        let inArgument operand =
            match originOf operand with
            | ValueSome(Within(root, offset)) ->
                match parameters |> List.tryFindIndex (fun parameter -> parameter.Id = root) with
                | Some index -> InsideArgument(index, offset)
                | None when lost root -> UnknownOrigin
                | None -> ConstantView
            | ValueSome(InSlot _)
            | ValueNone -> UnknownOrigin

        let returned =
            flow.Order
            |> List.choose (fun block ->
                match block.Terminator with
                | Return(values, _) -> Some(List.map inArgument values)
                | Branch _
                | BranchIf _
                | BranchLoopBack _
                | TrapAbort _ -> None)

        List.init results (fun index ->
            match returned |> List.map (List.item index) |> List.distinct with
            | [ agreed ] -> agreed
            | _ -> UnknownOrigin)
