namespace Leana.LLIR

/// A function's blocks in reverse postorder, with predecessors and dominators.
type ControlFlow =
    { Order: Block list
      Index: Map<BlockId, int>
      Blocks: Map<BlockId, Block>
      /// One entry per incoming edge, so a block reached twice from one branch appears twice.
      Predecessors: Map<BlockId, BlockId list>
      /// Absent for the entry block.
      ImmediateDominators: Map<BlockId, BlockId> }

module ControlFlow =

    let private successors (block: Block) : BlockId list =
        Operations.edges block.Terminator |> List.map _.Target

    let private reversePostorder (blocks: Map<BlockId, Block>) (entry: BlockId) : Block list =
        let rec visit (visited: Set<BlockId>, finished: Block list) (id: BlockId) =
            if visited.Contains id then
                visited, finished
            else
                let block = blocks[id]
                let visited, finished = List.fold visit (visited.Add id, finished) (successors block)
                visited, block :: finished

        visit (Set.empty, []) entry |> snd

    let private predecessorsOf (order: Block list) : Map<BlockId, BlockId list> =
        order
        |> List.collect (fun block -> successors block |> List.map (fun target -> target, block.Id))
        |> List.groupBy fst
        |> List.map (fun (target, edges) -> target, List.map snd edges)
        |> Map.ofList

    /// Cooper, Harvey and Kennedy's iterative algorithm over reverse-postorder numbers.
    let private dominatorNumbers (predecessors: int list array) : int array =
        let unknown = -1
        let dominators = Array.create predecessors.Length unknown
        dominators[0] <- 0

        let rec intersect left right =
            if left = right then left
            elif left > right then intersect dominators[left] right
            else intersect left dominators[right]

        let update node =
            let known = predecessors[node] |> List.filter (fun p -> dominators[p] <> unknown)
            let next = List.reduce intersect known
            let changed = dominators[node] <> next
            dominators[node] <- next
            changed

        let rec iterate () =
            let changes = [ 1 .. predecessors.Length - 1 ] |> List.map update

            if List.contains true changes then
                iterate ()

        iterate ()
        dominators

    let private immediateDominators order (index: Map<BlockId, int>) (predecessors: Map<BlockId, BlockId list>) =
        let ids = order |> List.map (fun (block: Block) -> block.Id) |> Array.ofList

        let numbered =
            ids
            |> Array.map (fun id ->
                predecessors
                |> Map.tryFind id
                |> Option.defaultValue []
                |> List.map (fun predecessor -> index[predecessor]))

        dominatorNumbers numbered
        |> Array.mapi (fun node dominator -> ids[node], ids[dominator])
        |> Array.skip 1
        |> Map.ofArray

    /// Requires that every edge target exists. Unreachable blocks are left out of `Order`.
    let build (blocks: Map<BlockId, Block>) (entry: BlockId) : ControlFlow =
        let order = reversePostorder blocks entry
        let index = order |> List.mapi (fun number block -> block.Id, number) |> Map.ofList
        let predecessors = predecessorsOf order

        { Order = order
          Index = index
          Blocks = blocks
          Predecessors = predecessors
          ImmediateDominators = immediateDominators order index predecessors }

    /// The block itself, then each block that dominates it, up to the entry.
    let rec dominatorChain (flow: ControlFlow) (block: BlockId) : BlockId list =
        match flow.ImmediateDominators.TryFind block with
        | Some parent -> block :: dominatorChain flow parent
        | None -> [ block ]

    let dominates (flow: ControlFlow) (dominator: BlockId) (block: BlockId) : bool =
        dominatorChain flow block |> List.contains dominator

    /// Each `br_loop_back`, with the block it ends.
    let latches (flow: ControlFlow) : (BlockId * LoopBack) list =
        flow.Order
        |> List.choose (fun block ->
            match block.Terminator with
            | BranchLoopBack loop -> Some(block.Id, loop)
            | Branch _
            | BranchIf _
            | Return _
            | TrapAbort _ -> None)

    /// The instruction that defines each value that is not a block parameter.
    let definitions (flow: ControlFlow) : Map<ValueId, Instruction> =
        flow.Order
        |> List.collect _.Instructions
        |> List.collect (fun instruction ->
            Operations.definitions instruction |> List.map (fun value -> value, instruction))
        |> Map.ofList

    /// True for an edge that goes back to the same block or an earlier one.
    let isBackward (flow: ControlFlow) (source: BlockId) (target: BlockId) : bool = flow.Index[target] <= flow.Index[source]
