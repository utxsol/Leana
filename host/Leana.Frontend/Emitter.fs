namespace Leana.Frontend

open Leana.LLIR

/// Names one linear value for as long as one owner has it, although each block gives it a new SSA
/// value. Naming it in the source moves it to a new owner.
[<Struct>]
type internal LinearId = LinearId of int

type internal LiveRegion =
    { Value: ValueId
      Type: RegionType
      Origin: Position }

/// One part of an expression's result. A region part is owned by whoever holds it.
type internal Component =
    | ScalarPart of Operand * ScalarWidth
    | RegionPart of LinearId * RegionType

type internal OpenBlock =
    { Id: BlockId
      Parameters: Parameter list
      /// Latest first.
      Instructions: Instruction list }

/// Where the pieces of one function came from, to give LLIR violations a position.
type internal FunctionOrigins =
    { Name: Position
      /// Where a region was used up, or else where the value was made.
      Values: Map<ValueId, Position>
      Blocks: Map<BlockId, Position>
      /// The two parts of each `join`, under the value its high part was passed as.
      Joins: Map<ValueId, JoinPart * JoinPart> }

/// A function while its body is being elaborated.
type internal FunctionState =
    { NextNumber: int
      ValueCount: int
      InstructionCount: int
      Block: OpenBlock
      /// Latest first.
      Finished: Block list
      Cu: ValueId
      Live: Map<LinearId, LiveRegion>
      Origins: FunctionOrigins }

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

/// Every ceiling of `Leana.LLIR.Limits` that hostile source could pass is checked as code is
/// emitted, so elaboration never builds much more than the validator would accept.
module internal Emitter =

    let emit: EmitBuilder = EmitBuilder()

    let failAt (position: Position) (fault: FrontendFault) : Emit<'T> = fun _ -> Fault.fail position fault

    let require (condition: bool) (position: Position) (fault: FrontendFault) : Emit<unit> =
        fun state -> if condition then Ok((), state) else Fault.fail position fault

    /// Threads an accumulator through the items, in constant stack.
    let fold (step: 'S -> 'T -> Emit<'S>) (initial: 'S) (items: 'T list) : Emit<'S> =
        fun state -> items |> Results.fold (fun (found, state) item -> step found item state) (initial, state)

    let map (step: 'T -> Emit<'U>) (items: 'T list) : Emit<'U list> =
        let add converted item =
            emit {
                let! value = step item
                return value :: converted
            }

        emit {
            let! reversed = fold add [] items
            return List.rev reversed
        }

    let start (name: Position) : FunctionState =
        { NextNumber = 0
          ValueCount = 0
          InstructionCount = 0
          Block =
            { Id = BlockId 0
              Parameters = []
              Instructions = [] }
          Finished = []
          Cu = ValueId 0
          Live = Map.empty
          Origins =
            { Name = name
              Values = Map.empty
              Blocks = Map.empty
              Joins = Map.empty } }

    /// Remembers what the source calls the two parts of a `join`.
    let recordJoin (high: ValueId) (parts: JoinPart * JoinPart) : Emit<unit> =
        fun state ->
            let joins = state.Origins.Joins.Add(high, parts)

            Ok(
                (),
                { state with
                    Origins = { state.Origins with Joins = joins } }
            )

    let private fresh: Emit<int> =
        fun state -> Ok(state.NextNumber, { state with NextNumber = state.NextNumber + 1 })

    let private locateValue (value: ValueId) (position: Position) (state: FunctionState) : FunctionState =
        { state with
            Origins =
                { state.Origins with
                    Values = state.Origins.Values.Add(value, position) } }

    let freshValue (position: Position) : Emit<ValueId> =
        emit {
            let! number = fresh
            let value = ValueId number

            return!
                fun state ->
                    let count = state.ValueCount + 1

                    if count > Limits.MaxValues then
                        Fault.fail position (Refused(TooManyValues count))
                    else
                        Ok(value, locateValue value position { state with ValueCount = count })
        }

    let freshBlock (position: Position) : Emit<BlockId> =
        emit {
            let! number = fresh
            let block = BlockId number

            return!
                fun state ->
                    let blocks = state.Origins.Blocks.Add(block, position)

                    if blocks.Count > Limits.MaxBlocks then
                        Fault.fail position (Refused(TooManyBlocks blocks.Count))
                    else
                        Ok(block, { state with Origins = { state.Origins with Blocks = blocks } })
        }

    let append (position: Position) (instruction: Instruction) : Emit<unit> =
        fun state ->
            let count = state.InstructionCount + 1

            if count > Limits.MaxInstructions then
                Fault.fail position (Refused(TooManyInstructions count))
            else
                let block =
                    { state.Block with
                        Instructions = instruction :: state.Block.Instructions }

                Ok(
                    (),
                    { state with
                        Block = block
                        InstructionCount = count }
                )

    /// Takes the compute-unit token for one operation and stores the one it gives back.
    let threadCu (position: Position) : Emit<CuThread> =
        emit {
            let! returned = freshValue position
            return! fun state -> Ok({ Taken = state.Cu; Returned = returned }, { state with Cu = returned })
        }

    // ---- Linear values ----

    /// What errors call a region that no variable holds.
    [<Literal>]
    let private ProducedRegion = "region"

    let private own (live: LiveRegion) : Emit<LinearId> =
        emit {
            let! number = fresh
            let id = LinearId number
            return! fun state -> Ok(id, { state with Live = state.Live.Add(id, live) })
        }

    let private release (position: Position) (name: string) (id: LinearId) : Emit<LiveRegion> =
        fun state ->
            match state.Live.TryFind id with
            | Some live -> Ok(live, { state with Live = state.Live.Remove id })
            | None -> Fault.fail position (LinearValueUsedTwice name)

    /// Uses a variable, which moves its region to a new owner.
    let move (position: Position) (name: string) (id: LinearId) : Emit<Component> =
        emit {
            let! live = release position name id
            let! owner = own live
            return RegionPart(owner, live.Type)
        }

    /// Uses up a region that an expression produced.
    let consume (position: Position) (id: LinearId) : Emit<ValueId> =
        emit {
            let! live = release position ProducedRegion id
            return! fun state -> Ok(live.Value, locateValue live.Value position state)
        }

    /// Uses up a part of an expression's result, and returns the value to pass on.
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

    /// Wraps values of known types as components, and starts tracking the regions among them.
    let toComponents (position: Position) (values: (ValueId * ValueType) list) : Emit<Component list> =
        values
        |> map (fun (value, valueType) ->
            match valueType with
            | Scalar width -> emit { return ScalarPart(Value value, width) }
            | Region region ->
                emit {
                    let! owner =
                        own
                            { Value = value
                              Type = region
                              Origin = position }

                    return RegionPart(owner, region)
                }
            | StackToken _
            | CuToken -> failAt position (NotAScalar valueType))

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

    let private renameLive: Emit<(LinearId * LiveRegion) list> =
        emit {
            let! regions = live

            return!
                regions
                |> Map.toList
                |> map (fun (id, region) ->
                    emit {
                        let! value = freshValue region.Origin
                        return id, { region with Value = value }
                    })
        }

    /// Opens a block whose parameters match what `edgeTo` passes, and returns the results.
    let openBlock (position: Position) (id: BlockId) (results: ValueType list) : Emit<Component list> =
        emit {
            let! numbers = map (fun _ -> freshValue position) results
            let values = List.zip numbers results
            let! renamed = renameLive
            let! cu = freshValue position

            let parameters =
                (values |> List.map (fun (value, valueType) -> { Id = value; Type = valueType }))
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

            return! toComponents position values
        }
