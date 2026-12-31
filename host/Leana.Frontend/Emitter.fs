namespace Leana.Frontend

open Leana.LLIR

/// Names one linear value for as long as one owner has it, although each block gives it a new SSA
/// value. Naming it in the source moves it to a new owner.
[<Struct>]
type internal LinearId = LinearId of int

/// Where a region lies in the region it was split from.
[<Struct>]
type internal Place = { Root: ValueId; Start: uint32 }

type internal LiveRegion =
    { Value: ValueId
      Type: RegionType
      Place: Place }

/// One part of an expression's result. A region part is owned by whoever holds it.
type internal Component =
    | ScalarPart of Operand * ScalarWidth
    | RegionPart of LinearId * RegionType

/// What a region is to the block that receives it.
type internal Slot =
    /// Part of the result of the code before, by position.
    | ResultSlot of int
    /// Still held by its owner.
    | OwnedSlot of LinearId

/// The regions that cross a block boundary, as runs of neighbours.
///
/// LLIR forgets where a region came from once it is a block parameter, so two halves passed one by
/// one could never be joined again. Each run therefore crosses joined, and is split again on the
/// other side. Neither costs an instruction in either target.
type internal Layout = (Slot * RegionType) list list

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
      Blocks: Map<BlockId, Position> }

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
              Blocks = Map.empty } }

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
    let consume (position: Position) (id: LinearId) : Emit<LiveRegion> =
        emit {
            let! live = release position ProducedRegion id
            return! fun state -> Ok(live, locateValue live.Value position state)
        }

    /// Uses up a part of an expression's result, and returns the value to pass on.
    let toOperand (position: Position) (part: Component) : Emit<Operand> =
        match part with
        | ScalarPart(operand, _) -> emit { return operand }
        | RegionPart(id, _) ->
            emit {
                let! region = consume position id
                return Value region.Value
            }

    /// Gives a region that an operation produced its owner.
    let place (region: LiveRegion) : Emit<Component> =
        emit {
            let! owner = own region
            return RegionPart(owner, region.Type)
        }

    /// Wraps values of known types as components. Each region among them is a root of its own.
    let toComponents (position: Position) (values: (ValueId * ValueType) list) : Emit<Component list> =
        values
        |> map (fun (value, valueType) ->
            match valueType with
            | Scalar width -> emit { return ScalarPart(Value value, width) }
            | Region region ->
                place
                    { Value = value
                      Type = region
                      Place = { Root = value; Start = 0u } }
            | StackToken _
            | CuToken -> failAt position (NotAScalar valueType))

    let live: Emit<Map<LinearId, LiveRegion>> = fun state -> Ok(state.Live, state)

    // ---- Leaving a block ----

    let private follows (low: LiveRegion) (high: LiveRegion) : bool =
        low.Place.Root = high.Place.Root
        && uint64 low.Place.Start + uint64 low.Type.Length = uint64 high.Place.Start

    /// The order of the runs depends only on the slots, so that two arms can be compared.
    let private runsOf (regions: (Slot * LiveRegion) list) : (Slot * LiveRegion) list list =
        let extend runs (slot, region) =
            match runs with
            | ((_, previous) :: _ as run) :: others when follows previous region -> ((slot, region) :: run) :: others
            | _ -> [ slot, region ] :: runs

        regions
        |> List.sortBy (fun (slot, region) -> region.Place.Root, region.Place.Start, region.Type.Length, slot)
        |> List.fold extend []
        |> List.map List.rev
        |> List.sortBy (List.map fst >> List.min)

    let private joinRun position (run: (Slot * LiveRegion) list) : Emit<Operand> =
        let joinNext low (_, high: LiveRegion) =
            emit {
                let! joined = freshValue position

                do!
                    append
                        position
                        (RegionJoin
                            { Joined = joined
                              Low = low
                              High = high.Value })

                return joined
            }

        emit {
            let! whole = fold joinNext (snd run.Head).Value run.Tail
            return Value whole
        }

    let private slotsOf (results: Component list) (regions: Map<LinearId, LiveRegion>) : (Slot * LiveRegion) list =
        let resultSlots =
            results
            |> List.indexed
            |> List.choose (fun (index, part) ->
                match part with
                | RegionPart(id, _) -> Some(id, ResultSlot index)
                | ScalarPart _ -> None)
            |> Map.ofList

        regions
        |> Map.toList
        |> List.map (fun (id, region) -> resultSlots.TryFind id |> Option.defaultValue (OwnedSlot id), region)

    /// The arguments of an edge that hands over `results`, every other live region and the
    /// compute-unit token, with the layout the target needs to unpack them.
    let packUp (position: Position) (results: Component list) : Emit<Layout * Operand list> =
        let scalars =
            results
            |> List.choose (fun part ->
                match part with
                | ScalarPart(operand, _) -> Some operand
                | RegionPart _ -> None)

        emit {
            let! regions = live
            let runs = slotsOf results regions |> runsOf
            let! joined = map (joinRun position) runs
            let layout = runs |> List.map (List.map (fun (slot, region) -> slot, region.Type))
            return! fun state -> Ok((layout, scalars @ joined @ [ Value state.Cu ]), state)
        }

    let closeBlock (terminator: Terminator) : Emit<unit> =
        fun state ->
            let finished: Block =
                { Id = state.Block.Id
                  Parameters = state.Block.Parameters
                  CuCharge = 0UL
                  Instructions = List.rev state.Block.Instructions
                  Terminator = terminator }

            Ok((), { state with Finished = finished :: state.Finished })

    // ---- Entering a block ----

    let private wholeOf (run: (Slot * RegionType) list) : ValueType =
        Region
            { snd run.Head with
                Length = run |> List.sumBy (fun (_, region) -> region.Length) }

    /// Splits a run that arrived as one region.
    let private splitRun position (root: ValueId, run: (Slot * RegionType) list) : Emit<(Slot * LiveRegion) list> =
        let piece value start (slot, region) =
            slot,
            { Value = value
              Type = region
              Place = { Root = root; Start = start } }

        let splitNext (rest, start, found) (slot, region: RegionType) =
            emit {
                let! low = freshValue position
                let! high = freshValue position

                do!
                    append
                        position
                        (RegionSplit
                            { Low = low
                              High = high
                              Region = rest
                              At = region.Length })

                return high, start + region.Length, piece low start (slot, region) :: found
            }

        let last = List.last run

        emit {
            let! rest, start, found = run |> List.take (run.Length - 1) |> fold splitNext (root, 0u, [])
            return piece rest start last :: found
        }

    /// Makes each unpacked region available again, and returns those that are results.
    let private settle (regions: (Slot * LiveRegion) list) : Emit<Map<int, Component>> =
        regions
        |> fold
            (fun results (slot, region) ->
                match slot with
                | OwnedSlot id ->
                    fun state -> Ok(results, { state with Live = state.Live.Add(id, region) })
                | ResultSlot index ->
                    emit {
                        let! part = place region
                        return Map.add index part results
                    })
            Map.empty

    let private beginBlock (id: BlockId) (parameters: Parameter list) (cu: ValueId) : Emit<unit> =
        fun state ->
            Ok(
                (),
                { state with
                    Block =
                        { Id = id
                          Parameters = parameters @ [ { Id = cu; Type = CuToken } ]
                          Instructions = [] }
                    Cu = cu
                    Live = Map.empty }
            )

    let private freshParameters position (types: ValueType list) : Emit<Parameter list> =
        types
        |> map (fun valueType ->
            emit {
                let! value = freshValue position
                return { Id = value; Type = valueType }
            })

    /// Opens a block whose parameters match what `packUp` passes, and returns the results.
    let openBlock position (id: BlockId) (results: ValueType list) (layout: Layout) : Emit<Component list> =
        let isScalar (_, valueType) = not (RegionTypes.isRegion valueType)
        let scalarResults = results |> List.indexed |> List.filter isScalar

        emit {
            let! scalars = scalarResults |> List.map snd |> freshParameters position
            let! wholes = layout |> List.map wholeOf |> freshParameters position
            let! cu = freshValue position
            do! beginBlock id (scalars @ wholes) cu
            let! pieces = List.zip (wholes |> List.map _.Id) layout |> map (splitRun position)
            let! regionParts = pieces |> List.concat |> settle
            let! scalarParts = scalars |> List.map (fun scalar -> scalar.Id, scalar.Type) |> toComponents position

            let parts =
                List.zip (List.map fst scalarResults) scalarParts
                |> List.fold (fun (found: Map<int, Component>) (index, part) -> found.Add(index, part)) regionParts

            return parts |> Map.toList |> List.map snd
        }

    /// Opens a function's first block. Its parameters are the function's own.
    let openEntry position (id: BlockId) (parameters: ValueType list) : Emit<Component list> =
        emit {
            let! received = freshParameters position parameters
            let! cu = freshValue position
            do! beginBlock id received cu
            return! received |> List.map (fun parameter -> parameter.Id, parameter.Type) |> toComponents position
        }
