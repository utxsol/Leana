/// Builders for tactic programs used by several test files.
module Leana.TacticSandbox.Tests.Programs

open System.Threading
open System.Threading.Tasks
open Leana.TacticContracts
open Leana.TacticSandbox
open Xunit

let limits = SandboxLimits.defaults

let program (entry: Tactic) : TacticProgram = { Entry = entry; Macros = [] }

let call (name: string) : Tactic = Tactic.Call(MacroName name)

let compileWith (limits: SandboxLimits) (source: TacticProgram) : CompiledTactic =
    match TacticEngine.compile limits source with
    | Ok tactic -> tactic
    | Error error -> failwith $"did not compile: %A{error}"

let runWith (limits: SandboxLimits) (source: TacticProgram) (createHost: ITacticMeter -> ITacticHost) : Task<TacticRun> =
    TacticEngine.runAsync createHost (compileWith limits source) CancellationToken.None

let scripted (_: ITacticMeter) : ITacticHost = ScriptedHost()

/// A tactic that proves nothing but always succeeds.
let harmless: Tactic = Tactic.Trace "step"

/// A loop nest that needs far more trips than any fuel budget allows.
let endless: Tactic =
    Tactic.Repeat(System.Int32.MaxValue, Tactic.Repeat(System.Int32.MaxValue, harmless))

let assertAborted (expected: TacticAbort) (run: TacticRun) : unit =
    Assert.Equal(TacticOutcome.Aborted expected, run.Outcome)

/// How long a stopped tactic may take to return. Generous for a loaded build machine; a tactic
/// that nothing stops would take years.
let stopLimit = System.TimeSpan.FromSeconds 5.0
