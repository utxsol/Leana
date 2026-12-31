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

    let private locate origins (error: ValidationError) : FrontendError =
        Fault.at (positionOf origins error.Location) (Refused error.Violation)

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

            let llir =
                { Name = ModuleName
                  Profile = PortableDual
                  Rodata = []
                  ExternSymbols = []
                  Functions = List.map fst elaborated }

            return! Planner.plan llir |> Result.bind Validator.validate |> Result.mapError (locate origins)
        }
