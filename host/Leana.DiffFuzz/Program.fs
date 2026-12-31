/// `leana-diff`: runs one program on both targets and compares them.
module Leana.DiffFuzz.Program

open System
open System.IO
open System.Threading
open System.Threading.Tasks
open Leana.LLIR
open Leana.Codegen.X64

[<Literal>]
let private CrossTarget = "--cross-target"

/// Zero, both signs' extremes, and values whose 32-bit negation has bit 31 set.
let private smokeOperands: (uint64 * uint64) list =
    [ 0UL, 1UL
      1UL, 3UL
      1UL, 0UL
      0x7FFFFFFFUL, 0xFFFFFFFFUL
      0x80000000UL, 0x8000000000000000UL
      0xFFFFFFFFUL, 7UL
      UInt64.MaxValue, UInt64.MaxValue ]

let private describe (run: DualRun) : string =
    let verdict = if run.Divergences.IsEmpty then "agree" else $"DIVERGE {run.Divergences}"
    let interpreter, jit = Comparison.cuOf run.Svm.Interpreter, Comparison.cuOf run.Svm.Jit
    $"{Convert.ToHexStringLower run.Account}: {verdict}, interpreter {interpreter} CU, JIT {jit} CU"

/// Writes `smoke.kcert` next to the two programs.
let private writeCertificate directory (build: DualBuild) cancel : Task<Result<unit, string>> =
    task {
        match CertificateDraft.encode build with
        | Error error -> return Error $"no certificate: {error}"
        | Ok bytes ->
            match OutputFile.claim directory "" "smoke" ".kcert" with
            | Error fault -> return Error $"no certificate: {fault}"
            | Ok path ->
                do! OutputFile.write path bytes cancel
                return Ok()
    }

let private compareTargets config (build: DualBuild) cancel : Task<int> =
    task {
        let accounts = smokeOperands |> List.map (fun (a, b) -> SmokeProgram.account a b)

        match! DualTarget.run config build accounts cancel with
        | Error error ->
            eprintfn $"leana-diff: {error}"
            return ExitCode.NoResult
        | Ok runs ->
            printfn $"claimed at most {build.Sbpf.WorstCaseCu} CU"
            runs |> List.iter (describe >> printfn "%s")

            return
                if runs |> List.forall _.Divergences.IsEmpty then
                    ExitCode.Success
                else
                    ExitCode.Diverged
    }

let private smoke (config: RunnerConfig) (directory: string) (cancel: CancellationToken) : Task<int> =
    task {
        Directory.CreateDirectory directory |> ignore

        match SmokeProgram.compile () with
        | Error error ->
            eprintfn $"leana-diff: {error}"
            return ExitCode.NoResult
        | Ok validated ->
            match! DualTarget.build directory validated cancel with
            | Error error ->
                eprintfn $"leana-diff: {error}"
                return ExitCode.NoResult
            | Ok build ->
                match! writeCertificate directory build cancel with
                | Ok() -> return! compareTargets config build cancel
                | Error message ->
                    eprintfn $"leana-diff: {message}"
                    return ExitCode.NoResult
    }

let private runCommand (arguments: string array) (cancel: CancellationToken) : Task<int> =
    match arguments, Runners.tryFromEnvironment () with
    | [| NativeHost.Command; library |], _ -> NativeHost.run library Console.In Console.Out cancel
    | [| CrossTarget; directory |], ValueSome config -> smoke config directory cancel
    | [| CrossTarget; _ |], ValueNone ->
        eprintfn "leana-diff: LEANA_LITESVM_RUNNER does not name the LiteSVM runner"
        Task.FromResult ExitCode.NoResult
    | _ ->
        eprintfn "usage: leana-diff --cross-target <output directory>"
        Task.FromResult ExitCode.Usage

[<EntryPoint>]
let main (arguments: string array) : int =
    use stop = new CancellationTokenSource()

    Console.CancelKeyPress.Add(fun request ->
        request.Cancel <- true
        stop.Cancel())

    // The process has nothing else to do, so its one thread may wait here.
    (runCommand arguments stop.Token).GetAwaiter().GetResult()
