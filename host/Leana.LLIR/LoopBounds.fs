namespace Leana.LLIR

/// The range a loop counter takes in every pass, established by `LoopBounds`.
type Induction = { Counter: ValueId; Largest: uint64 }

/// Backward edges must be `br_loop_back`, target a strictly dominating header, and carry a trip
/// count that can be checked here.
///
/// The spec takes the trip count from a Stage 5 proof. Until those terms exist, a loop is accepted
/// only in the counted form `counter = start; do ... while (counter + step <u limit)`, whose trip
/// count follows from its literals. This module is the one place to replace when Stage 5 lands.
module internal LoopBounds =

    let private checkEdge func (flow: ControlFlow) (source: BlockId) (edge: Edge) : Result<unit, ValidationError> =
        let error = Violation.at (Location.inBlock func source) (UnannotatedBackEdge edge.Target)
        Results.require (not (ControlFlow.isBackward flow source edge.Target)) error

    let private definitionsOf (flow: ControlFlow) : Map<ValueId, Instruction> =
        flow.Order
        |> List.collect _.Instructions
        |> List.collect (fun instruction -> Operations.definitions instruction |> List.map (fun v -> v, instruction))
        |> Map.ofList

    /// The arguments every other predecessor passes for one header parameter.
    let private startValues (flow: ControlFlow) (latch: BlockId) (header: BlockId) position : Operand list =
        flow.Predecessors[header]
        |> List.distinct
        |> List.filter (fun predecessor -> predecessor <> latch)
        |> List.collect (fun predecessor -> Operations.edges flow.Blocks[predecessor].Terminator)
        |> List.filter (fun edge -> edge.Target = header)
        |> List.choose (fun edge -> List.tryItem position edge.Arguments)

    let private literals (operands: Operand list) : uint64 list voption =
        let values =
            operands
            |> List.choose (fun operand ->
                match operand with
                | Literal value -> Some value
                | Value _ -> None)

        if values.Length = operands.Length && not values.IsEmpty then
            ValueSome values
        else
            ValueNone

    /// Passes made when the counter starts at `start` and the loop repeats while the next value is
    /// below `limit`. `ValueNone` if the counter could wrap around. Producers reach this through
    /// `Planner.countedTrips` so a claimed bound and the checked one cannot drift apart.
    let internal passes (width: AluWidth) (start: uint64) (step: uint64) (limit: uint64) : uint64 voption =
        let largest = Widths.maxValue (Widths.ofAlu width)
        let highestCounter = if limit = 0UL then start else max start (limit - 1UL)

        if step = 0UL || step > largest || highestCounter > largest - step then ValueNone
        elif limit <= start then ValueSome 1UL
        else ValueSome((limit - start - 1UL) / step + 1UL)

    let private countedLoop (flow: ControlFlow) definitions latch (loop: LoopBack) : (Induction * uint64) voption =
        let header = flow.Blocks[loop.Header.Target]

        let counterAt next =
            loop.Header.Arguments
            |> List.tryFindIndex (fun argument -> argument = Value next)
            |> Option.bind (fun position ->
                List.tryItem position header.Parameters |> Option.map (fun p -> position, p.Id))

        match loop.Condition with
        | { Comparison = ULt
            Width = width
            Left = Value next
            Right = Literal limit } ->
            match counterAt next, Map.tryFind next definitions with
            | Some(position, counter), Some(Binary(_, addWidth, Add, Value from, Literal step)) when
                from = counter && addWidth = width
                ->
                match literals (startValues flow latch header.Id position) with
                | ValueSome starts ->
                    let induction =
                        { Counter = counter
                          Largest = max (List.max starts) (max limit 1UL - 1UL) }

                    passes width (List.min starts) step limit
                    |> ValueOption.filter (fun _ -> ValueOption.isSome (passes width (List.max starts) step limit))
                    |> ValueOption.map (fun count -> induction, count)
                | ValueNone -> ValueNone
            | _ -> ValueNone
        | _ -> ValueNone

    let private checkLoop func (flow: ControlFlow) definitions latch (loop: LoopBack) =
        let fail violation = Violation.at (Location.inBlock func latch) violation
        let header = loop.Header.Target

        result {
            let dominated = header <> latch && ControlFlow.dominates flow header latch
            do! Results.require dominated (fail (LoopHeaderDoesNotDominate header))
            do! checkEdge func flow latch loop.Exit
            do! Results.require (loop.MaxTrips > 0u) (fail LoopTripsZero)

            match countedLoop flow definitions latch loop with
            | ValueNone -> return! Error(fail LoopBoundNotJustified)
            | ValueSome(induction, needed) ->
                do! Results.require (uint64 loop.MaxTrips >= needed) (fail (LoopBoundUnderstated(loop.MaxTrips, needed)))
                return induction
        }

    /// Checks every backward edge and returns the range of each loop counter.
    let check (func: FunctionId) (flow: ControlFlow) : Result<Induction list, ValidationError> =
        let definitions = definitionsOf flow

        flow.Order
        |> Results.fold
            (fun inductions block ->
                match block.Terminator with
                | BranchLoopBack loop ->
                    checkLoop func flow definitions block.Id loop
                    |> Result.map (fun induction -> induction :: inductions)
                | Branch _
                | BranchIf _
                | Return _
                | TrapAbort _ ->
                    Operations.edges block.Terminator
                    |> Results.iter (checkEdge func flow block.Id)
                    |> Result.map (fun () -> inductions))
            []
