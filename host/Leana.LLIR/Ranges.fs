namespace Leana.LLIR

/// What the branches that dominate a block say about values there.
type GuardFacts =
    { UpperBounds: Map<ValueId, uint64>
      NonZero: Set<ValueId> }

/// What can be shown about values from literals, dominating branches and loop counters.
type Ranges =
    { Definitions: Map<ValueId, Instruction>
      Counters: Map<ValueId, uint64>
      Flow: ControlFlow
      Guards: Map<BlockId, GuardFacts> }

/// Discharges the two side conditions LLIR leaves to a proof: "this divisor is not zero" and
/// "this offset is in bounds".
///
/// The spec takes both from Stage 5. Until those proof terms exist, only facts that can be
/// recomputed from the code itself are accepted, so nothing is taken on trust. This module is the
/// one place to extend when Stage 5 lands.
module internal Ranges =

    let private negate (condition: Condition) : Condition voption =
        let flip comparison =
            ValueSome
                { condition with
                    Comparison = comparison }

        match condition.Comparison with
        | Eq -> flip Ne
        | Ne -> flip Eq
        | ULt -> flip UGe
        | ULe -> flip UGt
        | UGt -> flip ULe
        | UGe -> flip ULt
        | SLt -> flip SGe
        | SLe -> flip SGt
        | SGt -> flip SLe
        | SGe -> flip SLt
        | BitTest -> ValueNone

    /// What must hold when `target` is entered through the only edge that leads to it.
    let private entryGuard (flow: ControlFlow) (target: BlockId) : Condition voption =
        let guardOf condition (whenTrue: Edge) =
            if whenTrue.Target = target then ValueSome condition else negate condition

        match flow.Predecessors.TryFind target with
        | Some [ single ] ->
            match flow.Blocks[single].Terminator with
            | BranchIf(condition, whenTrue, _) -> guardOf condition whenTrue
            | BranchLoopBack loop -> guardOf loop.Condition loop.Header
            | Branch _
            | Return _
            | TrapAbort _ -> ValueNone
        | Some _
        | None -> ValueNone

    /// The value and the literal of a comparison written in that order.
    let private against (value: Operand) (literal: Operand) : (ValueId * uint64) voption =
        match value, literal with
        | Value value, Literal literal -> ValueSome(value, literal)
        | Value _, Value _
        | Literal _, Value _
        | Literal _, Literal _ -> ValueNone

    let private upperBoundOf (guard: Condition) : (ValueId * uint64) voption =
        let below =
            ValueOption.bind (fun (value, limit) ->
                if limit > 0UL then
                    ValueSome(value, limit - 1UL)
                else
                    ValueNone)

        match guard.Comparison with
        | ULt -> against guard.Left guard.Right |> below
        | UGt -> against guard.Right guard.Left |> below
        | ULe
        | Eq -> against guard.Left guard.Right
        | UGe -> against guard.Right guard.Left
        | Ne
        | SLt
        | SLe
        | SGt
        | SGe
        | BitTest -> ValueNone

    let private nonZeroIn (guard: Condition) : ValueId voption =
        let valueLeft = against guard.Left guard.Right
        let valueRight = against guard.Right guard.Left

        let whenLiteral (holds: uint64 -> bool) =
            ValueOption.bind (fun (value, literal) -> if holds literal then ValueSome value else ValueNone)

        match guard.Comparison with
        | Ne -> valueLeft |> ValueOption.orElse valueRight |> whenLiteral (fun literal -> literal = 0UL)
        // Anything above some number, or below which some number lies, is not zero.
        | UGt -> valueLeft |> ValueOption.map fst
        | ULt -> valueRight |> ValueOption.map fst
        | UGe
        | Eq -> valueLeft |> whenLiteral (fun literal -> literal > 0UL)
        | ULe
        | SLt
        | SLe
        | SGt
        | SGe
        | BitTest -> ValueNone

    let private addGuard (facts: GuardFacts) (guard: Condition) : GuardFacts =
        let upperBounds =
            match upperBoundOf guard with
            | ValueSome(value, bound) ->
                let known = facts.UpperBounds.TryFind value |> Option.defaultValue bound
                facts.UpperBounds.Add(value, min known bound)
            | ValueNone -> facts.UpperBounds

        { UpperBounds = upperBounds
          NonZero = nonZeroIn guard |> ValueOption.fold (fun known value -> Set.add value known) facts.NonZero }

    /// Each block inherits what holds in its immediate dominator, which the order lists before it.
    let private guardFacts (flow: ControlFlow) : Map<BlockId, GuardFacts> =
        let nothing =
            { UpperBounds = Map.empty
              NonZero = Set.empty }

        let step (known: Map<BlockId, GuardFacts>) (block: Block) =
            let inherited =
                flow.ImmediateDominators.TryFind block.Id
                |> Option.map (fun dominator -> known[dominator])
                |> Option.defaultValue nothing

            known.Add(block.Id, entryGuard flow block.Id |> ValueOption.fold addGuard inherited)

        List.fold step Map.empty flow.Order

    let rec private boundWithin depth (ranges: Ranges) (block: BlockId) (operand: Operand) : uint64 =
        match operand with
        | Literal value -> value
        | Value value ->
            let fromGuards = ranges.Guards[block].UpperBounds.TryFind value |> Option.toList
            let fromCounter = ranges.Counters.TryFind value |> Option.toList
            let fromDefinition =
                if depth < Limits.MaxRangeDepth then
                    definitionBound (depth + 1) ranges block value
                else
                    System.UInt64.MaxValue

            List.min (fromDefinition :: fromCounter @ fromGuards)

    and private definitionBound depth ranges block value : uint64 =
        let bound = boundWithin depth ranges block

        match ranges.Definitions.TryFind value with
        | Some(Binary(_, width, operator, left, Literal literal)) ->
            let largest = Widths.maxValue (Widths.ofAlu width)
            binaryBound largest operator (bound left) literal
        | Some(ZeroExtend(_, source)) -> bound (Value source)
        | Some(Truncate(_, target, source)) -> min (bound (Value source)) (Widths.maxValue target)
        | Some(RegionLoad load) when load.Result = value -> Widths.maxValue load.Width
        | Some _
        | None -> System.UInt64.MaxValue

    /// The bound of `left op literal`, or the type's largest value if the result might wrap.
    and private binaryBound largest operator left literal : uint64 =
        let unlessWrapped bound = if bound <= largest then bound else largest

        match operator with
        | And -> min left literal
        | Add -> unlessWrapped (WorstCase.add left literal)
        | Mul -> unlessWrapped (WorstCase.multiply left literal)
        | URemNz when literal > 0UL -> literal - 1UL
        | Sub
        | Or
        | Xor
        | Shl
        | LShr
        | AShr
        | UDivNz
        | URemNz -> largest

    /// An upper bound on an unsigned value where `block` runs.
    let upperBound (ranges: Ranges) (block: BlockId) (operand: Operand) : uint64 = boundWithin 0 ranges block operand

    let isNonZero (ranges: Ranges) (block: BlockId) (operand: Operand) : bool =
        match operand with
        | Literal value -> value <> 0UL
        | Value value -> ranges.Guards[block].NonZero.Contains value

    /// True when `offset + width <= length` on every path to `block`.
    let isInBounds (ranges: Ranges) block (offset: Operand) (width: uint32) (length: uint32) : bool =
        WorstCase.add (upperBound ranges block offset) (uint64 width) <= uint64 length

    let build (flow: ControlFlow) (counters: Induction list) : Ranges =
        { Definitions = ControlFlow.definitions flow
          Counters = counters |> List.map (fun c -> c.Counter, c.Largest) |> Map.ofList
          Flow = flow
          Guards = guardFacts flow }
