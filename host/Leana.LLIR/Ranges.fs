namespace Leana.LLIR

/// What can be shown about values from literals, dominating branches and loop counters.
type Ranges =
    { Definitions: Map<ValueId, Instruction>
      Counters: Map<ValueId, uint64>
      Flow: ControlFlow }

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

    let private guards (ranges: Ranges) (block: BlockId) : Condition list =
        ControlFlow.dominatorChain ranges.Flow block
        |> List.choose (fun id -> entryGuard ranges.Flow id |> ValueOption.toOption)

    let private guardedBound (value: ValueId) (guard: Condition) : uint64 =
        match guard.Comparison, guard.Left, guard.Right with
        | ULt, Value left, Literal limit when left = value && limit > 0UL -> limit - 1UL
        | UGt, Literal limit, Value right when right = value && limit > 0UL -> limit - 1UL
        | ULe, Value left, Literal limit when left = value -> limit
        | UGe, Literal limit, Value right when right = value -> limit
        | Eq, Value left, Literal exact when left = value -> exact
        | _ -> System.UInt64.MaxValue

    let rec private boundWithin depth (ranges: Ranges) (block: BlockId) (operand: Operand) : uint64 =
        match operand with
        | Literal value -> value
        | Value value ->
            let fromGuards = guards ranges block |> List.map (guardedBound value)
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

    let private guardExcludesZero (value: ValueId) (guard: Condition) : bool =
        match guard.Comparison, guard.Left, guard.Right with
        | Ne, Value left, Literal 0UL
        | Ne, Literal 0UL, Value left -> left = value
        | UGt, Value left, Literal _ -> left = value
        | ULt, Literal _, Value right -> right = value
        | (UGe | Eq), Value left, Literal limit -> left = value && limit > 0UL
        | _ -> false

    let isNonZero (ranges: Ranges) (block: BlockId) (operand: Operand) : bool =
        match operand with
        | Literal value -> value <> 0UL
        | Value value -> guards ranges block |> List.exists (guardExcludesZero value)

    /// True when `offset + width <= length` on every path to `block`.
    let isInBounds (ranges: Ranges) block (offset: Operand) (width: uint32) (length: uint32) : bool =
        WorstCase.add (upperBound ranges block offset) (uint64 width) <= uint64 length

    let build (flow: ControlFlow) (counters: Induction list) : Ranges =
        { Definitions = ControlFlow.definitions flow
          Counters = counters |> List.map (fun c -> c.Counter, c.Largest) |> Map.ofList
          Flow = flow }
