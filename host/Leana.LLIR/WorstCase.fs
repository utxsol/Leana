namespace Leana.LLIR

type LoopSpan<'Node> =
    { Header: 'Node
      Latch: 'Node
      MaxTrips: uint64 }

/// A control-flow graph with a cost per node. `Order` is topological once the loops' backward
/// edges are left out, and `Forward` lists only the other edges. Every header dominates its latch,
/// and no two loops share a header.
[<NoEquality; NoComparison>]
type CostGraph<'Node when 'Node: comparison> =
    { Order: 'Node list
      Forward: 'Node -> 'Node list
      Cost: 'Node -> uint64
      Loops: LoopSpan<'Node> list }

/// The most a graph can cost on any path (docs/LSBPF.md section 6.3).
///
/// Merges take the maximum. A loop of at most K passes costs K times its dearest pass plus its
/// header once more. Sums saturate at the largest u64, which is above every budget.
module WorstCase =

    let add (left: uint64) (right: uint64) : uint64 =
        if left > System.UInt64.MaxValue - right then
            System.UInt64.MaxValue
        else
            left + right

    let multiply (left: uint64) (right: uint64) : uint64 =
        if right <> 0UL && left > System.UInt64.MaxValue / right then
            System.UInt64.MaxValue
        else
            left * right

    /// The dearest cost of reaching the end of each node from `start`, inside `scope` only.
    let private pathCosts graph (cost: 'Node -> uint64) (scope: Set<'Node>) start =
        let visit (reached: Map<'Node, uint64>, finished: Map<'Node, uint64>) node =
            match reached.TryFind node with
            | None -> reached, finished
            | Some before ->
                let after = add before (cost node)

                let push (reached: Map<'Node, uint64>) next =
                    let best = reached.TryFind next |> Option.defaultValue 0UL
                    if scope.Contains next then reached.Add(next, max best after) else reached

                List.fold push reached (graph.Forward node), finished.Add(node, after)

        graph.Order
        |> List.filter scope.Contains
        |> List.fold visit (Map.ofList [ start, 0UL ], Map.empty)
        |> snd

    /// Every predecessor of every node, the loops' backward edges included.
    let private predecessorsOf graph : Map<'Node, 'Node list> =
        let forward =
            graph.Order
            |> List.collect (fun node -> graph.Forward node |> List.map (fun next -> next, node))

        forward @ (graph.Loops |> List.map (fun loop -> loop.Header, loop.Latch))
        |> List.groupBy fst
        |> List.map (fun (node, edges) -> node, List.map snd edges)
        |> Map.ofList

    /// The natural loop: the header, and every node that reaches the latch without passing it.
    /// Inner loops' backward edges are followed, or a block that leads to the latch only by
    /// going round an inner loop would be missed.
    let private loopBody (predecessors: Map<'Node, 'Node list>) (loop: LoopSpan<'Node>) : Set<'Node> =
        let rec walk (body: Set<'Node>) pending =
            match pending with
            | [] -> body
            | node :: rest when body.Contains node -> walk body rest
            | node :: rest ->
                let before = predecessors.TryFind node |> Option.defaultValue []
                walk (body.Add node) (before @ rest)

        walk (Set.singleton loop.Header) [ loop.Latch ]

    /// What each loop adds to its header, inner loops first so that outer passes include them.
    let private loopSurcharges graph : Map<'Node, uint64> =
        let charge (surcharges: Map<'Node, uint64>) (loop: LoopSpan<'Node>, body: Set<'Node>) =
            let extra node = surcharges.TryFind node |> Option.defaultValue 0UL
            let cost node = add (graph.Cost node) (extra node)
            let pass = (pathCosts graph cost body loop.Header)[loop.Latch]
            let repeats = add (multiply (loop.MaxTrips - 1UL) pass) (graph.Cost loop.Header)
            surcharges.Add(loop.Header, add (extra loop.Header) repeats)

        let predecessors = predecessorsOf graph

        graph.Loops
        |> List.map (fun loop -> loop, loopBody predecessors loop)
        |> List.sortBy (fun (_, body) -> body.Count)
        |> List.fold charge Map.empty

    /// The dearest path from the first node of `Order` to anywhere.
    let cost (graph: CostGraph<'Node>) : uint64 =
        let surcharges = loopSurcharges graph

        let total node =
            add (graph.Cost node) (surcharges.TryFind node |> Option.defaultValue 0UL)

        pathCosts graph total (Set.ofList graph.Order) graph.Order.Head
        |> Map.values
        |> Seq.max
