namespace Leana.Frontend

open Leana.LLIR

/// The surface language's one entry point. `Parser` states the grammar.
module Compiler =

    /// Nothing downstream reads a module's name, and the grammar has no way to give one.
    [<Literal>]
    let private ModuleName = "surface"

    let private firstPosition: Position = { Line = 1; Column = 1 }

    /// The most precise source position known for an LLIR location.
    let private positionOf (origins: Map<FunctionId, FunctionOrigins>) (location: Location) : Position =
        match location.Function |> ValueOption.bind (origins.TryFind >> ValueOption.ofOption) with
        | ValueNone -> firstPosition
        | ValueSome found ->
            let value = location.Value |> ValueOption.bind (found.Values.TryFind >> ValueOption.ofOption)
            let block = location.Block |> ValueOption.bind (found.Blocks.TryFind >> ValueOption.ofOption)
            value |> ValueOption.orElse block |> ValueOption.defaultValue found.Name

    let private blockAt (origins: FunctionOrigins) (block: BlockId) : Position =
        origins.Blocks.TryFind block |> Option.defaultValue origins.Name

    let private lossSite (names: Map<FunctionId, string>) (origins: FunctionOrigins) (loss: PlaceLoss) : LossSite =
        match loss with
        | AtMerge block -> AfterConditional(blockAt origins block)
        | AtLoop block -> AroundLoop(blockAt origins block)
        | AtCall callee -> InCallTo names[callee]

    let private apart names origins (cause: JoinCause) : PartsApart =
        match cause with
        | Unrelated -> SeparateOrigins
        | Misplaced(misplacement, low, high) -> WrongLayout(misplacement, low, high)
        | PlaceLost(side, loss) -> LostTrack(side, lossSite names origins loss)
        | LostAtTwoBlocks(first, second) -> LostAtTwoPlaces(blockAt origins first, blockAt origins second)
        | NotOnEveryPath block -> NotOnAllPaths(blockAt origins block)
        | AnalysisBudgetExhausted limit -> AnalysisTooLarge limit

    /// A refused `join` is told in the source's names. Every other violation is passed on.
    let private faultOf (names: Map<FunctionId, string>) origins (error: ValidationError) : FrontendFault =
        let found =
            error.Location.Function
            |> ValueOption.toOption
            |> Option.bind (fun func -> Map.tryFind func origins)

        match error.Violation, found with
        | JoinNotAdjacent(_, high, cause), Some origins ->
            match origins.Joins.TryFind high with
            | Some(lowPart, highPart) -> PartsNotAdjacent(lowPart, highPart, apart names origins cause)
            | None -> Refused error.Violation
        | violation, _ -> Refused violation

    let private locate names origins (error: ValidationError) : FrontendError =
        Fault.at (positionOf origins error.Location) (faultOf names origins error)

    /// Compiles source text to a PORTABLE_DUAL module that passed the LLIR validator, with frames,
    /// compute-unit charges and claims filled in. Total: any text gives a module or one positioned
    /// error, and the same text always gives the same result.
    ///
    /// Acceptance is the LLIR structural gate only. It is not a proof and certifies nothing.
    let compile (source: string) : Result<ValidatedModule, FrontendError> =
        result {
            let! tokens = Lexer.tokenize source
            let! definitions = Parser.parse tokens
            let! elaborated = Elaborator.elaborateAll definitions
            let origins = elaborated |> List.map (fun (func, origins) -> func.Id, origins) |> Map.ofList
            let names = elaborated |> List.map (fun (func, _) -> func.Id, func.Name) |> Map.ofList

            let llir =
                { Name = ModuleName
                  Profile = PortableDual
                  Rodata = []
                  ExternSymbols = []
                  Functions = List.map fst elaborated }

            return!
                Planner.plan llir
                |> Result.bind Validator.validate
                |> Result.mapError (locate names origins)
        }
