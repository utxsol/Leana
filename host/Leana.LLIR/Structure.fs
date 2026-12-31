namespace Leana.LLIR

/// Shape checks that every later pass relies on: unique names, known blocks, a clean entry.
module internal Structure =

    let private isIdentifier (name: string) : bool =
        let isLetter c = System.Char.IsAsciiLetter c || c = '_'

        name <> ""
        && isLetter name[0]
        && Seq.forall (fun c -> isLetter c || System.Char.IsAsciiDigit c) name

    let private checkIdentifiers (error: string -> ValidationError) (names: string list) =
        names
        |> Results.iter (fun name -> Results.require (isIdentifier name) (error name))

    /// Rules that need no function body: a bounded, non-empty set of functions, and every name
    /// that becomes a linker symbol an identifier.
    let checkModule (llir: Module) : Result<unit, ValidationError> =
        let fail violation = Violation.at Location.wholeModule violation
        let count = llir.Functions.Length
        let names = llir.Functions |> List.map _.Name

        result {
            do! Results.require (count > 0) (fail EmptyModule)
            do! Results.require (count <= Limits.MaxFunctions) (fail (TooManyFunctions count))
            do! llir.Functions |> Results.unique _.Id (DuplicateFunction >> fail)
            do! names |> Results.unique id (DuplicateFunctionName >> fail)
            do! names |> checkIdentifiers (InvalidFunctionName >> fail)
            do! llir.ExternSymbols |> checkIdentifiers (InvalidExternSymbol >> fail)
        }

    /// Bounds a function's size, and with it the depth of every later recursion.
    let private checkSize (func: Function) : Result<unit, ValidationError> =
        let within limit violation actual =
            Results.require (actual <= limit) (Violation.at (Location.inFunction func.Id) (violation actual))

        let defined (block: Block) =
            block.Parameters.Length
            + (block.Instructions |> List.sumBy (Operations.definitions >> List.length))

        result {
            do! within Limits.MaxBlocks TooManyBlocks func.Blocks.Length
            let instructions = func.Blocks |> List.sumBy _.Instructions.Length
            do! within Limits.MaxInstructions TooManyInstructions instructions
            do! within Limits.MaxValues TooManyValues (func.Blocks |> List.sumBy defined)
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
                do! checkSize func
                do! func.Blocks |> Results.unique _.Id (fun id -> atBlock id DuplicateBlock)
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
