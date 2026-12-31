namespace Leana.TacticSandbox

open System
open System.Reflection
open System.Runtime.CompilerServices
open System.Threading
open System.Threading.Tasks
open Leana.TacticContracts

/// Why a tactic program could not be compiled.
[<RequireQualifiedAccess>]
type CompileError =
    | InvalidProgram of ProgramError
    | RejectedByGate of GateRejection

/// How a run ended.
[<RequireQualifiedAccess>]
type TacticOutcome =
    /// The tactic returned. Whether the goals are really closed is for the kernel to decide.
    | Finished of TacticStatus
    | Aborted of TacticAbort
    /// The host, or the runtime, threw an exception that is not part of the contract.
    | Faulted of exceptionType: string * message: string

type TacticRun =
    {
        Outcome: TacticOutcome
        FuelUsed: int64
        /// Tracks the run's load context, so callers can prove that it was unloaded.
        LoadContext: WeakReference
    }

/// A tactic that passed the gate, with the limits it was checked against.
type CompiledTactic =
    internal
        { Assembly: SandboxGate.AdmittedAssembly
          Limits: SandboxLimits }

type private TacticEntry = delegate of ITacticHost * ITacticMeter -> TacticStatus

module TacticEngine =

    /// Validates a program, lowers it to CIL and puts the result through the gate.
    let compile (limits: SandboxLimits) (program: TacticProgram) : Result<CompiledTactic, CompileError> =
        ProgramValidation.validate limits program
        |> Result.mapError CompileError.InvalidProgram
        |> Result.bind (fun valid ->
            CilEmitter.emit valid
            |> SandboxGate.admit limits
            |> Result.mapError CompileError.RejectedByGate)
        |> Result.map (fun assembly -> { Assembly = assembly; Limits = limits })

    /// Kept out of line so that no caller's stack frame holds a reference into the load context.
    [<MethodImpl(MethodImplOptions.NoInlining)>]
    let private invoke (context: TacticLoadContext) (tactic: CompiledTactic) host meter : TacticStatus =
        use image = SandboxGate.openImage tactic.Assembly
        let assembly = context.LoadFromStream image

        assembly.GetTypes()
        |> Array.collect _.GetMethods(BindingFlags.Public ||| BindingFlags.Static)
        |> Array.find (fun method -> method.Name = TacticShape.EntryName)
        |> _.CreateDelegate<TacticEntry>()
        |> _.Invoke(host, meter)

    let private outcomeOf (run: unit -> TacticStatus) : TacticOutcome =
        try
            TacticOutcome.Finished(run ())
        with
        | :? TacticAbortException as abort -> TacticOutcome.Aborted abort.Reason
        | error -> TacticOutcome.Faulted(error.GetType().Name, error.Message)

    [<MethodImpl(MethodImplOptions.NoInlining)>]
    let private runInContext (createHost: ITacticMeter -> ITacticHost) (tactic: CompiledTactic) cancellation =
        let context = TacticLoadContext()
        let meter = TacticMeter(tactic.Limits, cancellation)

        try
            let outcome = outcomeOf (fun () -> invoke context tactic (createHost meter) meter)

            { Outcome = outcome
              FuelUsed = meter.FuelUsed
              LoadContext = WeakReference context }
        finally
            context.Unload()

    /// Runs a tactic on its own thread, whose stack is sized for the call-depth limit. The caller is never blocked.
    let runAsync
        (createHost: ITacticMeter -> ITacticHost)
        (tactic: CompiledTactic)
        (cancellation: CancellationToken)
        : Task<TacticRun> =
        let completion = TaskCompletionSource<TacticRun> TaskCreationOptions.RunContinuationsAsynchronously

        let body () : unit =
            try
                completion.SetResult(runInContext createHost tactic cancellation)
            with error ->
                completion.SetException error

        let thread = Thread(body, tactic.Limits.ThreadStackBytes)
        thread.IsBackground <- true
        thread.Name <- TacticShape.AssemblyName
        thread.Start()
        completion.Task
