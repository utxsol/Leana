namespace Leana.LLIR

/// Shape checks that every later pass relies on: unique names, known blocks, a clean entry.
module internal Structure =

    let private duplicates (items: 'T list) : 'T list =
        items |> List.countBy id |> List.filter (fun (_, count) -> count > 1) |> List.map fst

    let private isIdentifier (name: string) : bool =
        let isLetter c = System.Char.IsAsciiLetter c || c = '_'

        name <> ""
        && isLetter name[0]
        && Seq.forall (fun c -> isLetter c || System.Char.IsAsciiDigit c) name

    let checkFunctionNames (llir: Module) : Result<unit, ValidationError> =
        let fail violation = Violation.at Location.wholeModule violation
        let ids = llir.Functions |> List.map _.Id
        let names = llir.Functions |> List.map _.Name

        result {
            do! duplicates ids |> Results.iter (fun id -> Error(fail (DuplicateFunction id)))
            do! duplicates names |> Results.iter (fun name -> Error(fail (DuplicateFunctionName name)))

            do!
                names
                |> Results.iter (fun name -> Results.require (isIdentifier name) (fail (InvalidFunctionName name)))
        }

    let private checkSingleDefinitions (func: Function) : Result<unit, ValidationError> =
        let defined (block: Block) =
            (block.Parameters |> List.map _.Id)
            @ (block.Instructions |> List.collect Operations.definitions)
            |> List.map (fun value -> block.Id, value)

        let record (seen: Set<ValueId>) (block, value) =
            let error = Violation.at (Location.atValue func.Id block value) DuplicateValue
            Results.require (not (seen.Contains value)) error |> Result.map (fun () -> seen.Add value)

        func.Blocks |> List.collect defined |> Results.fold record Set.empty |> Result.map ignore

    let private checkEdgeTargets (func: Function) (blocks: Map<BlockId, Block>) : Result<unit, ValidationError> =
        func.Blocks
        |> Results.iter (fun block ->
            Operations.edges block.Terminator
            |> Results.iter (fun edge ->
                let error = Violation.at (Location.inBlock func.Id block.Id) (UnknownBlock edge.Target)
                Results.require (blocks.ContainsKey edge.Target) error))

    let private checkEntry (func: Function) (entry: Block) (flow: ControlFlow) : Result<unit, ValidationError> =
        let fail violation = Violation.at (Location.inBlock func.Id entry.Id) violation
        let expected = func.Parameters @ [ CuToken ]

        result {
            do! Results.require ((entry.Parameters |> List.map _.Type) = expected) (fail EntryParametersMismatch)
            do! Results.require (not (flow.Predecessors.ContainsKey entry.Id)) (fail EntryBlockHasPredecessor)
        }

    /// Checks the shape of one function and returns its control flow.
    let check (func: Function) : Result<ControlFlow, ValidationError> =
        let atBlock id violation = Violation.at (Location.inBlock func.Id id) violation

        match func.Blocks with
        | [] -> Error(Violation.at (Location.inFunction func.Id) FunctionWithoutBlocks)
        | entry :: _ ->
            result {
                do!
                    duplicates (func.Blocks |> List.map _.Id)
                    |> Results.iter (fun id -> Error(atBlock id DuplicateBlock))

                do! checkSingleDefinitions func
                let blocks = func.Blocks |> List.map (fun block -> block.Id, block) |> Map.ofList
                do! checkEdgeTargets func blocks
                let flow = ControlFlow.build blocks entry.Id

                do!
                    func.Blocks
                    |> Results.iter (fun block ->
                        Results.require (flow.Index.ContainsKey block.Id) (atBlock block.Id UnreachableBlock))

                do! checkEntry func entry flow
                return flow
            }
