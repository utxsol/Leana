namespace Leana.LLIR

/// Where things sit in a frame, measured downward from its top: first the spill area, then the
/// slots from the most to the least aligned. Sizes are multiples of alignments, so nothing is padded.
module FrameLayout =

    let private roundUp (bytes: uint64) : uint64 =
        let align = uint64 Limits.FrameAlign
        (bytes + align - 1UL) / align * align

    let frameBytes (slots: StackSlot list) (spillBytes: uint32) : uint64 =
        roundUp (uint64 spillBytes + (slots |> List.sumBy (fun slot -> uint64 slot.Size)))

    /// How far below the top of the frame each slot begins.
    let slotDepths (frame: FrameDescriptor) : Map<SlotId, uint32> =
        frame.Slots
        |> List.sortByDescending _.Align
        |> List.mapFold (fun depth slot -> (slot.Id, depth + slot.Size), depth + slot.Size) frame.SpillBytes
        |> fst
        |> Map.ofList

/// Frames, compute units, call depth, stack totals and syscall masks.
module internal Resources =

    let private callees (func: Function) : FunctionId list =
        func.Blocks
        |> List.collect _.Instructions
        |> List.choose (fun instruction ->
            match Operations.effect instruction with
            | DirectCall callee -> Some callee
            | StaticSyscall _
            | SlotReset _
            | NoEffect -> None)
        |> List.distinct

    /// Functions ordered so that every callee comes before its callers.
    let bottomUp (llir: Module) : Result<Function list, ValidationError> =
        let functions = llir.Functions |> List.map (fun func -> func.Id, func) |> Map.ofList

        let rec visit (path: Set<FunctionId>) (ordered: Function list) id =
            if path.Contains id then
                Error(Violation.at (Location.inFunction id) RecursiveCall)
            elif ordered |> List.exists (fun func -> func.Id = id) then
                Ok ordered
            else
                match functions.TryFind id with
                | None -> Error(Violation.at Location.wholeModule (UnknownFunction id))
                | Some func ->
                    callees func
                    |> Results.fold (visit (path.Add id)) ordered
                    |> Result.map (fun ordered -> ordered @ [ func ])

        llir.Functions |> List.map _.Id |> Results.fold (visit Set.empty) []

    let private checkSlot (func: Function) (slot: StackSlot) : Result<unit, ValidationError> =
        let wellFormed =
            slot.Size > 0u
            && slot.Align > 0u
            && slot.Align <= Limits.FrameAlign
            && System.UInt32.IsPow2 slot.Align
            && slot.Size % slot.Align = 0u

        Results.require wellFormed (Violation.at (Location.inFunction func.Id) (InvalidSlot slot.Id))

    /// Unique, well-formed slots that fit in a frame. Runs before any pass walks a slot's bytes.
    let checkSlots (func: Function) : Result<unit, ValidationError> =
        let fail violation = Violation.at (Location.inFunction func.Id) violation
        let slots = func.Frame.Slots
        let total = FrameLayout.frameBytes slots 0u
        let reported = uint32 (min total (uint64 System.UInt32.MaxValue))

        result {
            do! slots |> Results.unique _.Id (DuplicateSlot >> fail)
            do! Results.iter (checkSlot func) slots
            do! Results.require (total <= uint64 Limits.MaxFrameBytes) (fail (FrameTooLarge reported))
        }

    /// The declared frame size, spill area included. Requires `checkSlots`.
    let checkFrame (func: Function) : Result<unit, ValidationError> =
        let fail violation = Violation.at (Location.inFunction func.Id) violation
        let frame = func.Frame

        result {
            do! Results.require (frame.SpillBytes % Limits.FrameAlign = 0u) (fail (InvalidAlignment frame.SpillBytes))
            do! Results.require (frame.FrameBytes <= Limits.MaxFrameBytes) (fail (FrameTooLarge frame.FrameBytes))
            let computed = FrameLayout.frameBytes frame.Slots frame.SpillBytes
            let mismatch = FrameBytesMismatch(frame.FrameBytes, computed)
            do! Results.require (uint64 frame.FrameBytes = computed) (fail mismatch)
        }

    /// The dearest path through a function, using its callees' claims.
    let worstCaseCu (claims: Map<FunctionId, uint64>) (flow: ControlFlow) : uint64 =
        let calleeCost instruction =
            match Operations.effect instruction with
            | DirectCall callee -> claims[callee]
            | StaticSyscall _
            | SlotReset _
            | NoEffect -> 0UL

        let cost (block: Block) =
            block.Instructions
            |> List.map calleeCost
            |> List.fold WorstCase.add block.CuCharge

        let loops =
            ControlFlow.latches flow
            |> List.map (fun (latch, loop) ->
                { LoopSpan.Header = loop.Header.Target
                  Latch = latch
                  MaxTrips = uint64 loop.MaxTrips })

        WorstCase.cost
            { Order = flow.Order |> List.map _.Id
              Forward =
                fun id ->
                    Operations.edges flow.Blocks[id].Terminator
                    |> List.map _.Target
                    |> List.filter (fun target -> not (ControlFlow.isBackward flow id target))
              Cost = fun id -> cost flow.Blocks[id]
              Loops = loops }

    let checkCu (claims: Map<FunctionId, uint64>) (func: Function) (facts: FunctionFacts) : Result<unit, ValidationError> =
        let fail violation = Violation.at (Location.inFunction func.Id) violation
        let claimed = func.Claims.MaxCu

        result {
            do!
                func.Blocks
                |> Results.iter (fun block ->
                    let needed = CuCharge.syscallCost facts.Types block
                    let tooLow = CuChargeTooLow(block.CuCharge, needed)

                    Results.require
                        (block.CuCharge >= needed)
                        (Violation.at (Location.inBlock func.Id block.Id) tooLow))

            do! Results.require (claimed <= Limits.MaxCu) (fail (CuClaimAboveCeiling claimed))
            let worstCase = worstCaseCu claims facts.Flow
            do! Results.require (worstCase <= claimed) (fail (CuClaimExceeded(claimed, worstCase)))
        }

    /// Call depth and stack bytes, counting the function's own frame.
    let stackUse (used: Map<FunctionId, uint32 * uint32>) (func: Function) : uint32 * uint32 =
        let below = callees func |> List.map (fun callee -> used[callee])
        let deepest = below |> List.map fst |> List.fold max 0u
        let largest = below |> List.map snd |> List.fold max 0u
        deepest + 1u, largest + func.Frame.FrameBytes

    let checkStack (used: Map<FunctionId, uint32 * uint32>) (func: Function) : Result<unit, ValidationError> =
        let fail violation = Violation.at (Location.inFunction func.Id) violation
        let depth, bytes = used[func.Id]
        let claims = func.Claims
        let depthClaim, stackClaim = claims.MaxCallDepth, claims.MaxCumulativeStack

        result {
            do! Results.require (depthClaim <= Limits.MaxCallDepth) (fail (CallDepthClaimAboveCeiling depthClaim))
            do! Results.require (depth <= depthClaim) (fail (CallDepthExceeded(depthClaim, depth)))

            do!
                Results.require
                    (stackClaim <= Limits.MaxCumulativeStack)
                    (fail (CumulativeStackClaimAboveCeiling stackClaim))

            do! Results.require (bytes <= stackClaim) (fail (CumulativeStackExceeded(stackClaim, bytes)))
        }

    /// Every syscall the function's own code can make on sBPF.
    let private ownSyscalls (func: Function) : Syscall list =
        let fromInstruction instruction =
            match Operations.effect instruction with
            | StaticSyscall call -> [ call.Syscall ]
            | DirectCall _
            | SlotReset _
            | NoEffect -> Operations.impliedSyscall instruction |> ValueOption.map fst |> ValueOption.toList

        let fromTerminator terminator =
            match terminator with
            | TrapAbort _ -> [ Abort ]
            | Branch _
            | BranchIf _
            | BranchLoopBack _
            | Return _ -> []

        func.Blocks
        |> List.collect (fun block ->
            fromTerminator block.Terminator @ List.collect fromInstruction block.Instructions)
        |> List.distinct

    let syscallMask (masks: Map<FunctionId, uint64>) (func: Function) : uint64 =
        let own = ownSyscalls func |> List.map Syscalls.mask
        callees func |> List.map (fun callee -> masks[callee]) |> List.append own |> List.fold (|||) 0UL

    let checkSyscalls (masks: Map<FunctionId, uint64>) (func: Function) : Result<unit, ValidationError> =
        let fail violation = Violation.at (Location.inFunction func.Id) violation
        let declared = func.Claims.SyscallMask
        let missing = masks[func.Id] &&& ~~~declared

        result {
            do! Results.require (declared &&& ~~~Syscalls.assignedMask = 0UL) (fail ReservedSyscallBit)

            do!
                Syscalls.all
                |> Results.iter (fun syscall ->
                    Results.require (missing &&& Syscalls.mask syscall = 0UL) (fail (SyscallNotDeclared syscall)))
        }

    /// Computes a value per function, callees first.
    let summarize (compute: Map<FunctionId, 'T> -> Function -> 'T) (ordered: Function list) : Map<FunctionId, 'T> =
        ordered
        |> List.fold (fun (known: Map<FunctionId, 'T>) func -> known.Add(func.Id, compute known func)) Map.empty
