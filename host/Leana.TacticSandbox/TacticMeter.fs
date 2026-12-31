namespace Leana.TacticSandbox

open System.Runtime.CompilerServices
open System.Threading
open Leana.TacticContracts

/// Why the sandbox stopped a tactic before it returned.
[<RequireQualifiedAccess>]
type TacticAbort =
    | FuelExhausted
    | CallDepthExceeded
    | Cancelled
    /// The meter was called in a way the emitter never produces.
    | MeterMisused

/// Unwinds a tactic. Tactics cannot catch it, because the gate rejects exception handlers.
type internal TacticAbortException(reason: TacticAbort) =
    inherit System.Exception($"tactic aborted: {reason}")
    member _.Reason: TacticAbort = reason

type internal TacticMeter(limits: SandboxLimits, cancellation: CancellationToken) =
    let mutable fuelLeft = limits.Fuel
    let mutable depth = 0

    let abort (reason: TacticAbort) : unit = raise (TacticAbortException reason)

    member _.FuelUsed: int64 = limits.Fuel - fuelLeft

    interface ITacticMeter with
        member _.ConsumeFuel(amount: int32) : unit =
            if cancellation.IsCancellationRequested then
                abort TacticAbort.Cancelled

            if amount < 1 then
                abort TacticAbort.MeterMisused

            // Fuel stays at zero once spent, so a host that swallowed the abort is stopped at its next step.
            if int64 amount > fuelLeft then
                fuelLeft <- 0L
                abort TacticAbort.FuelExhausted

            fuelLeft <- fuelLeft - int64 amount

        member _.EnterCall() : unit =
            // A .NET stack overflow kills the process. The depth limit is the real bound; the stack probe backs it up.
            if depth >= limits.MaxCallDepth || not (RuntimeHelpers.TryEnsureSufficientExecutionStack()) then
                abort TacticAbort.CallDepthExceeded

            depth <- depth + 1

        member _.LeaveCall() : unit =
            if depth < 1 then
                abort TacticAbort.MeterMisused

            depth <- depth - 1
