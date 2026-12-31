namespace Leana.LLIR

/// Fills in the frame, charge and claim fields of a module whose code is otherwise complete.
///
/// For producers of LLIR: the elaborator and hand-written fixtures. The result still has to pass
/// `Validator.validate`, which recomputes everything it accepts.
module Planner =

    /// Saved registers on x86-64 (five, rounded to 16 bytes) and the `sol_memcmp_` result cell.
    [<Literal>]
    let private BackendReserveBytes = 64u

    [<Literal>]
    let private CellBytes = 8u

    let private planFrame (facts: FunctionFacts) (func: Function) : FrameDescriptor =
        let cells = CellBytes * uint32 (Allocation.peakPressure facts)
        let spill = uint32 (FrameLayout.frameBytes [] cells) + BackendReserveBytes

        { func.Frame with
            SpillBytes = spill
            FrameBytes = uint32 (FrameLayout.frameBytes func.Frame.Slots spill) }

    let private planCharges (facts: FunctionFacts) (func: Function) : Block list =
        func.Blocks
        |> List.mapi (fun index block ->
            let entryMoves = if index = 0 then func.Parameters.Length else 0

            { block with
                CuCharge = CuCharge.estimate facts.Types entryMoves block })

    let private planFunction (facts: Map<FunctionId, FunctionFacts>) (planned: Function list) (func: Function) =
        let withFrame =
            { func with
                Frame = planFrame facts[func.Id] func
                Blocks = planCharges facts[func.Id] func }

        let entry = withFrame.Blocks.Head.Id
        let blocks = withFrame.Blocks |> List.map (fun block -> block.Id, block) |> Map.ofList
        let ordered = planned @ [ withFrame ]
        let claims = planned |> List.map (fun callee -> callee.Id, callee.Claims.MaxCu) |> Map.ofList
        let depth, stack = (Resources.summarize Resources.stackUse ordered)[func.Id]

        planned
        @ [ { withFrame with
                Claims =
                    { MaxCu = Resources.worstCaseCu claims (ControlFlow.build blocks entry)
                      MaxCallDepth = depth
                      MaxCumulativeStack = stack
                      SyscallMask = (Resources.summarize Resources.syscallMask ordered)[func.Id] } } ]

    /// Functions come back ordered callees first.
    let plan (llir: Module) : Result<Module, ValidationError> =
        result {
            let! ordered = Resources.bottomUp llir

            let! facts =
                ordered
                |> Results.map (fun func ->
                    Validator.analyze llir func |> Result.map (fun facts -> func.Id, facts))

            return
                { llir with
                    Functions = ordered |> List.fold (planFunction (Map.ofList facts)) [] }
        }

    /// Placeholder claims for a function that `plan` will complete.
    let unplanned: ResourceClaims =
        { MaxCu = 0UL
          MaxCallDepth = 0u
          MaxCumulativeStack = 0u
          SyscallMask = 0UL }

    /// The frame of a function that `plan` will complete.
    let frameOf (slots: StackSlot list) : FrameDescriptor =
        { Slots = slots
          SpillBytes = 0u
          FrameBytes = 0u }

    /// Passes a counted loop makes when the counter starts at `start`, steps by `step`, and repeats
    /// while strictly below `limit`. `ValueNone` if the counter could wrap around. Producers use this
    /// so a claimed `MaxTrips` and the checked trip count cannot drift apart.
    let countedTrips (width: AluWidth) (start: uint64) (step: uint64) (limit: uint64) : uint64 voption =
        LoopBounds.passes width start step limit
