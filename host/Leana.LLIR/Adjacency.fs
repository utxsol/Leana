namespace Leana.LLIR

/// A parameter of a block other than the entry block.
[<Struct>]
type internal MergedParameter = { Block: BlockId; Position: int }

/// At every entry to their block, `Second` starts `Distance` bytes after `First`. Both are
/// parameters of that block.
[<Struct>]
type internal Claim =
    { First: ValueId
      Second: ValueId
      Distance: int64 }

/// What is known at one point about whether one region starts `distance` bytes after another.
type internal Relation =
    | Holds
    /// Both are counted from one older region, at these starts, which are not that far apart.
    | Elsewhere of first: int64 * second: int64
    /// It holds if this claim does.
    | Rests of Claim
    | TwoBlocks of first: BlockId * second: BlockId
    | NoRelation

/// A join that is right only if a claim is.
[<NoEquality; NoComparison>]
type internal Demand =
    { Claim: Claim
      Error: JoinCause -> ValidationError }

/// Two regions can stay neighbours where paths meet although each path brings them from somewhere
/// else. A join of two parameters of one block that have no origin of their own therefore rests on
/// a claim about that block, which is right if every edge into it passes the two that far apart,
/// either visibly or by a claim about an earlier entry of some block.
///
/// The claims a join rests on are all shown together, so they may use one another. That is sound by
/// induction on the run of a program: take the first entry at which one of them is wrong. The edge
/// taken there showed it from facts that hold for every run, or from claims about entries before
/// this one, which are right. So there is no first one. A block that only backward edges could
/// justify does not exist, since every block is first entered through a forward edge, and that edge
/// is examined like any other.
module internal Adjacency =

    /// Every edge examined for a claim costs one unit. One function gets this many, however they
    /// are spread over its joins.
    [<Literal>]
    let MaxEdgeExaminations = 65536

    let private claim (first: ValueId) (second: ValueId) (distance: int64) : Claim =
        let (ValueId left), (ValueId right) = first, second

        if left < right then
            { First = first
              Second = second
              Distance = distance }
        else
            { First = second
              Second = first
              Distance = -distance }

    /// Whether `second` starts `distance` bytes after `first`, where both are origins at one point.
    let relate
        (merged: Map<ValueId, MergedParameter>)
        (first: Origin)
        (second: Origin)
        (distance: int64)
        : Relation =
        match Provenance.startsOf first second with
        | ValueSome(struct (start, next)) ->
            if next - start = distance then Holds else Elsewhere(start, next)
        | ValueNone ->
            match first, second with
            | Within(root, start), Within(other, next) ->
                match merged.TryFind root, merged.TryFind other with
                | Some left, Some right when left.Block = right.Block ->
                    Rests(claim root other (start + distance - next))
                | Some left, Some right -> TwoBlocks(left.Block, right.Block)
                | Some _, None
                | None, Some _
                | None, None -> NoRelation
            | Within _, InSlot _
            | InSlot _, Within _
            | InSlot _, InSlot _ -> NoRelation

    /// The arguments of every edge into each block, in the order the blocks and their edges have.
    let private incoming (flow: ControlFlow) : Map<BlockId, Operand array list> =
        flow.Order
        |> List.collect (fun block -> Operations.edges block.Terminator)
        |> List.groupBy _.Target
        |> List.map (fun (target, edges) -> target, edges |> List.map (fun edge -> Array.ofList edge.Arguments))
        |> Map.ofList

    [<NoEquality; NoComparison>]
    type private Search =
        { OriginOf: Operand -> Origin voption
          Merged: Map<ValueId, MergedParameter>
          Incoming: Map<BlockId, Operand array list> }

    type private Progress =
        { /// The distance each pair of parameters was claimed to have.
          Claimed: Map<struct (ValueId * ValueId), int64>
          /// Claims whose edges are still to be examined, last first.
          Open: Claim list
          Examined: int }

    let private examine (search: Search) (claimed: Claim) (progress: Progress) (arguments: Operand array) =
        let target = search.Merged[claimed.First].Block
        let first = search.OriginOf arguments[search.Merged[claimed.First].Position]
        let second = search.OriginOf arguments[search.Merged[claimed.Second].Position]
        let progress = { progress with Examined = progress.Examined + 1 }

        if progress.Examined > MaxEdgeExaminations then
            Error(AnalysisBudgetExhausted MaxEdgeExaminations)
        else
            match first, second with
            | ValueSome first, ValueSome second ->
                match relate search.Merged first second claimed.Distance with
                | Holds -> Ok progress
                | Rests needed ->
                    Ok
                        { progress with
                            Open = needed :: progress.Open }
                | TwoBlocks(left, right) -> Error(LostAtTwoBlocks(left, right))
                | Elsewhere _
                | NoRelation -> Error(NotOnEveryPath target)
            | ValueSome _, ValueNone
            | ValueNone, ValueSome _
            | ValueNone, ValueNone -> Error(NotOnEveryPath target)

    /// Examines the edges of one claim, unless it was already.
    let private expand (search: Search) (progress: Progress) (claimed: Claim) : Result<Progress, JoinCause> =
        let pair = struct (claimed.First, claimed.Second)
        let block = search.Merged[claimed.First].Block

        match progress.Claimed.TryFind pair with
        | Some distance when distance = claimed.Distance -> Ok progress
        | Some _ -> Error(NotOnEveryPath block)
        | None ->
            let progress =
                { progress with
                    Claimed = progress.Claimed.Add(pair, claimed.Distance) }

            search.Incoming[block] |> Results.fold (examine search claimed) progress

    /// Shows one claim and everything it rests on. The open claims are a list, not the call stack,
    /// because a module decides how long a chain of them is.
    let private establish (search: Search) (progress: Progress) (claimed: Claim) : Result<Progress, JoinCause> =
        let mutable state = Ok { progress with Open = [ claimed ] }
        let mutable finished = false

        while not finished do
            match state with
            | Ok({ Open = next :: rest } as current) -> state <- expand search { current with Open = rest } next
            | Ok { Open = [] }
            | Error _ -> finished <- true

        state

    /// Shows every demand, in order, or returns the error of the first that fails. `originOf` must
    /// answer for the arguments of every edge, so all blocks must have been typed.
    let discharge
        (originOf: Operand -> Origin voption)
        (merged: Map<ValueId, MergedParameter>)
        (flow: ControlFlow)
        (demands: Demand list)
        : Result<unit, ValidationError> =
        match demands with
        | [] -> Ok()
        | _ :: _ ->
            let search =
                { OriginOf = originOf
                  Merged = merged
                  Incoming = incoming flow }

            let show progress demand =
                establish search progress demand.Claim |> Result.mapError demand.Error

            let start =
                { Claimed = Map.empty
                  Open = []
                  Examined = 0 }

            demands |> Results.fold show start |> Result.map ignore
