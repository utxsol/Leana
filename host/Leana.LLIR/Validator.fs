namespace Leana.LLIR

/// A module that passed every LLIR rule, with what the backends need to know about it.
///
/// Only `Validator.validate` can make one, so a backend cannot be handed unchecked LLIR. This is
/// the compiler's own structural gate. It is not a proof and grants nothing in the kernel.
type ValidatedModule =
    private
        { Source: Module
          FactsByFunction: Map<FunctionId, FunctionFacts>
          Ordered: Function list }

    member validated.Module: Module = validated.Source
    member validated.Facts(func: FunctionId) : FunctionFacts = validated.FactsByFunction[func]
    /// Every callee before its callers.
    member validated.CalleesFirst: Function list = validated.Ordered

module Validator =

    /// Shape, loops, types, linear tokens and stack initialization of one function.
    let private analyze
        (llir: Module)
        (summaries: Summaries)
        (func: Function)
        : Result<FunctionFacts * ResultOrigin list, ValidationError> =
        result {
            let! flow = Structure.check func
            do! Resources.checkSlots func
            let! counters = LoopBounds.check func.Id flow
            let! facts, results = Typing.check llir summaries func flow counters
            do! StackInit.check func.Id facts
            return facts, results
        }

    /// Analyzes functions that come callees first. `Resources.bottomUp` made that order and refused
    /// recursion, so every summary a call uses comes from a body that already passed.
    let internal analyzeAll
        (llir: Module)
        (ordered: Function list)
        : Result<Map<FunctionId, FunctionFacts>, ValidationError> =
        let add (facts: Map<FunctionId, FunctionFacts>, summaries: Summaries) (func: Function) =
            analyze llir summaries func
            |> Result.map (fun (found, results) -> facts.Add(func.Id, found), summaries.Add(func.Id, results))

        ordered |> Results.fold add (Map.empty, Map.empty) |> Result.map fst

    let private checkResources (llir: Module) (ordered: Function list) (facts: Map<FunctionId, FunctionFacts>) =
        result {
            let claims = llir.Functions |> List.map (fun func -> func.Id, func.Claims.MaxCu) |> Map.ofList
            let stack = Resources.summarize Resources.stackUse ordered
            do! Results.iter Resources.checkFrame ordered
            do! ordered |> Results.iter (fun func -> Resources.checkCu claims func facts[func.Id])
            do! Results.iter (Resources.checkStack stack) ordered

            match llir.Profile with
            | PortableDual ->
                let masks = Resources.summarize Resources.syscallMask ordered
                do! Results.iter (Resources.checkSyscalls masks) ordered
            | NativeX64Ext -> ()
        }

    /// Runs every rule in a fixed order and reports the first violation.
    let validate (llir: Module) : Result<ValidatedModule, ValidationError> =
        result {
            do! Structure.checkModule llir
            do! Profile.checkRodata llir
            do! Results.iter (Profile.checkFunction llir) llir.Functions
            let! ordered = Resources.bottomUp llir
            let! facts = analyzeAll llir ordered
            do! checkResources llir ordered facts

            return
                { Source = llir
                  FactsByFunction = facts
                  Ordered = ordered }
        }
