namespace Leana.LLIR

/// Where a region lies in memory, as far as the validator can work it out.
///
/// This is not an `Address`. An address says how a backend forms a pointer in this function. An
/// origin says which older region the pointer is known to point into, whoever formed it. Only the
/// check that two regions are neighbours reads it. It is internal, so no backend can.
///
/// `Within(root, offset)` states: this region starts `offset` bytes after the region that `root`
/// held when it was last defined.
type internal Origin =
    | Within of root: ValueId * offset: uint32
    | InSlot of SlotWindow

/// What a caller learns about one result of a function, worked out from the function's body.
type internal ResultOrigin =
    /// On every path the result starts this many bytes into the region passed as that argument.
    | InsideArgument of index: int * offset: uint32
    | UnknownOrigin

/// The results of functions that were already checked. Nothing in a module can state one.
type internal Summaries = Map<FunctionId, ResultOrigin list>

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

    let private ofOperand (originOf: ValueId -> Origin option) (operand: Operand) : Origin option =
        match operand with
        | Value value -> originOf value
        | Literal _ -> None

    /// Where a call's result lies, given where its arguments lie.
    let ofResult originOf (arguments: Operand list) (result': ValueId, summary: ResultOrigin) : Origin =
        match summary with
        | UnknownOrigin -> own result'
        | InsideArgument(index, offset) ->
            match ofOperand originOf arguments[index] with
            | Some origin -> advance origin offset
            | None -> own result'

    /// The origins of a block's parameters. One keeps an origin only if every forward edge gives it
    /// the same one. Forward predecessors come first in the order blocks are checked in. A loop's
    /// backward edge does not, so `contradicted` compares it once its block has been checked.
    let ofParameters originOf (flow: ControlFlow) (block: BlockId) (parameters: ValueId list) : Origin list =
        let given =
            flow.Predecessors.TryFind block
            |> Option.defaultValue []
            |> List.distinct
            |> List.filter (fun source -> not (ControlFlow.isBackward flow source block))
            |> List.collect (fun source -> Operations.edges flow.Blocks[source].Terminator)
            |> List.filter (fun edge -> edge.Target = block)
            |> List.map (fun edge -> List.map (ofOperand originOf) edge.Arguments)

        let agree left right = if left = right then left else None

        match given with
        | [] -> List.map own parameters
        | first :: others ->
            List.fold (List.map2 agree) first others
            |> List.map2 (fun parameter agreed -> agreed |> Option.defaultValue (own parameter)) parameters

    let private passedBack (flow: ControlFlow) : (ValueId * Operand) list =
        ControlFlow.latches flow
        |> List.collect (fun (_, loop) ->
            List.zip (flow.Blocks[loop.Header.Target].Parameters |> List.map _.Id) loop.Header.Arguments)

    let loopParameters (flow: ControlFlow) : Set<ValueId> = passedBack flow |> List.map fst |> Set.ofList

    /// Loop parameters whose origin the loop's body does not preserve. A parameter that is its own
    /// origin claims nothing, so nothing can contradict it.
    let contradicted originOf (flow: ControlFlow) : Set<ValueId> =
        passedBack flow
        |> List.filter (fun (parameter, argument) ->
            match originOf parameter with
            | Some claimed -> claimed <> own parameter && ofOperand originOf argument <> Some claimed
            | None -> false)
        |> List.map fst
        |> Set.ofList

    /// What every return agrees on about each of `results` results.
    let summarize originOf (flow: ControlFlow) (results: int) : ResultOrigin list =
        let parameters = flow.Order.Head.Parameters

        let inArguments operand =
            match ofOperand originOf operand with
            | Some(Within(root, offset)) ->
                match parameters |> List.tryFindIndex (fun parameter -> parameter.Id = root) with
                | Some index -> InsideArgument(index, offset)
                | None -> UnknownOrigin
            | Some(InSlot _)
            | None -> UnknownOrigin

        let returned =
            flow.Order
            |> List.choose (fun block ->
                match block.Terminator with
                | Return(values, _) -> Some(List.map inArguments values)
                | Branch _
                | BranchIf _
                | BranchLoopBack _
                | TrapAbort _ -> None)

        List.init results (fun index ->
            match returned |> List.map (List.item index) |> List.distinct with
            | [ agreed ] -> agreed
            | _ -> UnknownOrigin)
