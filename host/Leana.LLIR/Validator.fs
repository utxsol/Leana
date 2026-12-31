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
    let internal analyze (llir: Module) (func: Function) : Result<FunctionFacts, ValidationError> =
        result {
            let! flow = Structure.check func
            do! Resources.checkSlots func
            let! counters = LoopBounds.check func.Id flow
            let! facts = Typing.check llir func flow counters
            do! StackInit.check func.Id facts
            return facts
        }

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

            let! facts =
                llir.Functions
                |> Results.map (fun func -> analyze llir func |> Result.map (fun facts -> func.Id, facts))

            let facts = Map.ofList facts
            let! ordered = Resources.bottomUp llir
            do! checkResources llir ordered facts

            return
                { Source = llir
                  FactsByFunction = facts
                  Ordered = ordered }
        }
