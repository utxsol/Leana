namespace Leana.Frontend

open Leana.LLIR

/// Names one linear value for as long as it exists, although each block gives it a new SSA value.
[<Struct>]
type internal LinearId = LinearId of int

type internal LiveRegion =
    { Value: ValueId
      Type: RegionType
      /// Where the expression that made it stands, for "never used" errors.
      Origin: Position }

/// One part of an expression's result.
type internal Component =
    | ScalarPart of Operand * ScalarWidth
    | RegionPart of LinearId * RegionType

type internal OpenBlock =
    { Id: BlockId
      Parameters: Parameter list
      /// Latest first.
      Instructions: Instruction list }

/// A function while its body is being elaborated.
type internal FunctionState =
    { NextNumber: int
      Block: OpenBlock
      Finished: Block list
      Cu: ValueId
      Live: Map<LinearId, LiveRegion>
      ValueOrigins: Map<ValueId, Position>
      BlockOrigins: Map<BlockId, Position> }

/// A step that may emit code, use up linear values, or fail.
type internal Emit<'T> = FunctionState -> Result<'T * FunctionState, FrontendError>

type internal EmitBuilder() =
    member _.Return(value: 'T) : Emit<'T> = fun state -> Ok(value, state)
    member _.ReturnFrom(step: Emit<'T>) : Emit<'T> = step

    member _.Bind(step: Emit<'T>, next: 'T -> Emit<'U>) : Emit<'U> =
        fun state ->
            match step state with
            | Ok(value, state) -> next value state
            | Error error -> Error error

    member _.Zero() : Emit<unit> = fun state -> Ok((), state)

    member _.Combine(first: Emit<unit>, second: Emit<'T>) : Emit<'T> =
        fun state ->
            match first state with
            | Ok((), state) -> second state
            | Error error -> Error error

    member _.Delay(body: unit -> Emit<'T>) : Emit<'T> = fun state -> body () state

module internal Emitter =

    let emit: EmitBuilder = EmitBuilder()

    let failAt (position: Position) (fault: FrontendFault) : Emit<'T> = fun _ -> Fault.fail position fault

    let require (condition: bool) (position: Position) (fault: FrontendFault) : Emit<unit> =
        if condition then emit.Zero() else failAt position fault

    let rec map (step: 'T -> Emit<'U>) (items: 'T list) : Emit<'U list> =
        match items with
        | [] -> emit { return [] }
        | item :: rest ->
            emit {
                let! first = step item
                let! others = map step rest
                return first :: others
            }

    let private fresh: Emit<int> =
        fun state -> Ok(state.NextNumber, { state with NextNumber = state.NextNumber + 1 })

    let freshValue (position: Position) : Emit<ValueId> =
        emit {
            let! number = fresh
            let value = ValueId number
            do! fun state -> Ok((), { state with ValueOrigins = state.ValueOrigins.Add(value, position) })
            return value
        }

    let freshBlock (position: Position) : Emit<BlockId> =
        emit {
            let! number = fresh
            let block = BlockId number
            do! fun state -> Ok((), { state with BlockOrigins = state.BlockOrigins.Add(block, position) })
            return block
        }

    let append (instruction: Instruction) : Emit<unit> =
        fun state ->
            let block =
                { state.Block with
                    Instructions = instruction :: state.Block.Instructions }

            Ok((), { state with Block = block })

    /// Takes the compute-unit token for one operation and stores the one it gives back.
    let threadCu (position: Position) : Emit<CuThread> =
        emit {
            let! returned = freshValue position
            return! fun state -> Ok({ Taken = state.Cu; Returned = returned }, { state with Cu = returned })
        }

    // ---- Linear values ----

    /// Starts tracking a region that must from now on be used exactly once.
    let track (position: Position) (value: ValueId) (region: RegionType) : Emit<Component> =
        emit {
            let! number = fresh
            let id = LinearId number

            let live =
                { Value = value
                  Type = region
                  Origin = position }

            do! fun state -> Ok((), { state with Live = state.Live.Add(id, live) })
            return RegionPart(id, region)
        }

    let consume (position: Position) (id: LinearId) : Emit<ValueId> =
        fun state ->
            match state.Live.TryFind id with
            | Some live -> Ok(live.Value, { state with Live = state.Live.Remove id })
            | None -> Fault.fail position LinearValueUsedTwice

    /// Uses a component as an operand, which uses up a region.
    let toOperand (position: Position) (part: Component) : Emit<Operand> =
        match part with
        | ScalarPart(operand, _) -> emit { return operand }
        | RegionPart(id, _) ->
            emit {
                let! value = consume position id
                return Value value
            }

    let live: Emit<Map<LinearId, LiveRegion>> = fun state -> Ok(state.Live, state)

    let restoreLive (regions: Map<LinearId, LiveRegion>) : Emit<unit> =
        fun state -> Ok((), { state with Live = regions })

    // ---- Blocks ----

    /// An edge that hands over `results`, then every live region, then the compute-unit token.
    let edgeTo (target: BlockId) (results: Operand list) : Emit<Edge> =
        fun state ->
            let regions = state.Live |> Map.toList |> List.map (fun (_, region) -> Value region.Value)

            Ok(
                { Target = target
                  Arguments = results @ regions @ [ Value state.Cu ] },
                state
            )

    let closeBlock (terminator: Terminator) : Emit<unit> =
        fun state ->
            let finished: Block =
                { Id = state.Block.Id
                  Parameters = state.Block.Parameters
                  CuCharge = 0UL
                  Instructions = List.rev state.Block.Instructions
                  Terminator = terminator }

            Ok((), { state with Finished = finished :: state.Finished })

    /// Opens a block whose parameters match what `edgeTo` passes, and returns the results' values.
    let openBlock (position: Position) (id: BlockId) (results: ValueType list) : Emit<ValueId list> =
        emit {
            let! values = map (fun _ -> freshValue position) results
            let! regions = live

            let! renamed =
                regions
                |> Map.toList
                |> map (fun (id, region) ->
                    emit {
                        let! value = freshValue region.Origin
                        return id, { region with Value = value }
                    })

            let! cu = freshValue position

            let parameters =
                List.map2 (fun value valueType -> { Id = value; Type = valueType }) values results
                @ (renamed |> List.map (fun (_, region) -> { Id = region.Value; Type = Region region.Type }))
                @ [ { Id = cu; Type = CuToken } ]

            do!
                fun state ->
                    Ok(
                        (),
                        { state with
                            Block =
                                { Id = id
                                  Parameters = parameters
                                  Instructions = [] }
                            Cu = cu
                            Live = Map.ofList renamed }
                    )

            return values
        }

    /// Wraps values of known types as components, tracking the regions among them.
    let toComponents (position: Position) (values: (ValueId * ValueType) list) : Emit<Component list> =
        values
        |> map (fun (value, valueType) ->
            match valueType with
            | Scalar width -> emit { return ScalarPart(Value value, width) }
            | Region region -> track position value region
            // The surface language has no syntax for either type.
            | StackToken _
            | CuToken -> failAt position (NotAScalar valueType))
