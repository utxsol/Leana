namespace Leana.LLIR

/// Where a region lies in memory, as far as the validator can work it out.
///
/// This is not an `Address`. An address says how a backend forms a pointer in one function. An
/// origin says which older region that pointer is known to point into, whoever formed it. Only the
/// check that two joined regions are neighbours reads origins. They are internal, so no backend can.
type internal Origin =
    /// The region starts `offset` bytes after the region that `root` held when it was last defined.
    | Within of root: ValueId * offset: uint32
    | InSlot of SlotWindow

/// What a caller learns about one result of a function, worked out from the function's body.
type internal ResultOrigin =
    /// On every path the result starts this many bytes into the region passed as that argument.
    | InsideArgument of index: int * offset: uint32
    | UnknownOrigin

/// The results of functions that were already checked. Nothing in a module can state one.
type internal Summaries = Map<FunctionId, ResultOrigin list>

/// How origins cross block and call boundaries. Every `originOf` returns `ValueNone` for an
/// operand that is not a region. All counts must already have been checked by typing.
module internal Provenance =

    /// The origin of a region about which nothing older is known.
    let own (value: ValueId) : Origin = Within(value, 0u)

    let advance (origin: Origin) (bytes: uint32) : Origin =
        match origin with
        | Within(root, offset) -> Within(root, offset + bytes)
        | InSlot window ->
            InSlot
                { window with
                    Start = window.Start + bytes }

    let areNeighbours (low: Origin) (lowLength: uint32) (high: Origin) : bool = high = advance low lowLength

    /// What the forward, or the backward, edges into a block pass, listed for each parameter.
    /// Empty if there are no such edges.
    let private passed (flow: ControlFlow) (block: BlockId) (backward: bool) : Operand list list =
        flow.Predecessors.TryFind block
        |> Option.defaultValue []
        |> List.distinct
        |> List.filter (fun source -> ControlFlow.isBackward flow source block = backward)
        |> List.collect (fun source -> Operations.edges flow.Blocks[source].Terminator)
        |> List.filter (fun edge -> edge.Target = block)
        |> List.map _.Arguments
        |> List.transpose

    /// The parameters of a block that every forward edge gives the same origin, with that origin.
    /// Forward predecessors must have been typed, which reverse postorder ensures.
    let entering
        (originOf: Operand -> Origin voption)
        (flow: ControlFlow)
        (block: Block)
        : (ValueId * Origin) list =
        match passed flow block.Id false with
        | [] -> []
        | columns ->
            List.zip block.Parameters columns
            |> List.choose (fun (parameter, given) ->
                match given |> List.map originOf |> List.distinct with
                | [ ValueSome agreed ] -> Some(parameter.Id, agreed)
                | _ -> None)

    /// The results of a call that the callee's summary places inside one of its arguments.
    let returning
        (originOf: Operand -> Origin voption)
        (summary: ResultOrigin list)
        (call: CallOperation)
        : (ValueId * Origin) list =
        List.zip call.Results summary
        |> List.choose (fun (value, result') ->
            match result' with
            | UnknownOrigin -> None
            | InsideArgument(index, offset) ->
                match originOf call.Arguments[index] with
                | ValueSome origin -> Some(value, advance origin offset)
                | ValueNone -> None)

    /// Each parameter that a backward edge passes to, with what those edges pass.
    let loopParameters (flow: ControlFlow) : (ValueId * Operand list) list =
        flow.Order
        |> List.collect (fun block ->
            match passed flow block.Id true with
            | [] -> []
            | columns -> List.zip (block.Parameters |> List.map _.Id) columns)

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
    /// says nothing.
    let summarize (originOf: Operand -> Origin voption) (flow: ControlFlow) (results: int) : ResultOrigin list =
        let parameters = flow.Order.Head.Parameters

        let inArgument operand =
            match originOf operand with
            | ValueSome(Within(root, offset)) ->
                parameters
                |> List.tryFindIndex (fun parameter -> parameter.Id = root)
                |> Option.map (fun index -> InsideArgument(index, offset))
                |> Option.defaultValue UnknownOrigin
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
