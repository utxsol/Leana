/// Runs the real CaDiCaL from `PATH`, and scripts that stand in for a broken one.
module Leana.Solvers.Tests.CadicalTests

open System
open System.Diagnostics
open System.IO
open System.Threading
open Leana.Solvers
open Leana.Solvers.Tests
open Leana.Solvers.Tests.Formulas
open Xunit

let private config = CadicalConfig.defaults

let private refuteWith (config: CadicalConfig) (formula: Cnf) =
    Cadical.refuteAsync config (ObligationId 0u) formula CancellationToken.None

/// Refutes a formula, checks the proof, and checks that the block states the formula that was asked.
let private refuteAndCheck (formula: Cnf) =
    task {
        match! refuteWith config formula with
        | Error error -> return failwith $"%A{error}"
        | Ok words ->
            match LratChecker.check words with
            | Error rejection -> return failwith $"the checker rejected CaDiCaL's proof: %A{rejection}"
            | Ok summary ->
                let asked = Cnf.clauses formula |> List.map (List.map Literal.toWord)
                Assert.Equal<uint32 list list>(asked, summary.InitialClauses)
                return summary
    }

[<Fact>]
let ``pigeonhole proofs check, and they delete clauses`` () =
    task {
        for holes in 2..7 do
            let! summary = refuteAndCheck (pigeonhole holes)
            Assert.True(summary.Additions > 0)

            if holes = 7 then
                Assert.True(summary.Deletions > 100, $"only {summary.Deletions} deletions")
    }

[<Fact>]
let ``bit-blasted proofs that addition is associative check`` () =
    task {
        for width in [ 1; 4; 8 ] do
            let! summary = refuteAndCheck (additionIsNotAssociative width)
            Assert.True(summary.Additions > 0)
    }

[<Fact>]
let ``CaDiCaL agrees with brute force on random formulas, and every proof checks`` () =
    task {
        let random = Random 20261231
        let mutable refuted = 0

        for _ in 1..300 do
            let formula = random3Sat random (random.Next(3, 9)) (random.Next(10, 60))

            if isSatisfiable formula then
                let! result = refuteWith config formula
                Assert.Equal(Error SolverError.Satisfiable, result)
            else
                let! _ = refuteAndCheck formula
                refuted <- refuted + 1

        Assert.InRange(refuted, 50, 250)
    }

[<Fact>]
let ``large random refutations check`` () =
    task {
        let random = Random 7

        for _ in 1..3 do
            let! summary = refuteAndCheck (random3Sat random 100 700)
            Assert.True(summary.Deletions > 0)
    }

[<Fact>]
let ``CaDiCaL writes no RAT steps with the options the adapter uses`` () =
    task {
        for formula in [ pigeonhole 7; additionIsNotAssociative 8 ] do
            let! summary = refuteAndCheck formula
            Assert.Equal(0, summary.RatSteps)
    }

[<Fact>]
let ``repeated literals and tautologies in the input do not shift clause IDs`` () =
    task {
        let! _ = refuteAndCheck (ofDimacs 2 [ [ 1; 1; 2 ]; [ 1; -1 ]; [ 1; -2 ]; [ -1; 2 ]; [ -1; -2; -1 ] ])
        return ()
    }

[<Fact>]
let ``a formula that contains the empty clause is refuted by that clause`` () =
    task {
        let! summary = refuteAndCheck (ofDimacs 1 [ [ 1 ]; [] ])
        Assert.Equal(1, summary.Additions)
        let! withoutVariables = refuteAndCheck (ofDimacs 0 [ [] ])
        Assert.Equal(1u, withoutVariables.MaxVariable)
    }

[<Fact>]
let ``the obligation carries the ID it was given`` () =
    task {
        match! Cadical.refuteAsync config (ObligationId 41u) (pigeonhole 2) CancellationToken.None with
        | Ok words -> Assert.Equal(41u, words[0])
        | Error error -> Assert.Fail $"%A{error}"
    }

[<Fact>]
let ``a satisfiable formula is reported as satisfiable`` () =
    task {
        let! result = refuteWith config (ofDimacs 2 [ [ 1; 2 ]; [ -1; 2 ] ])
        Assert.Equal(Error SolverError.Satisfiable, result)
    }

[<Fact>]
let ``giving up at the conflict limit is reported as unknown`` () =
    task {
        let! result = refuteWith { config with ConflictLimit = ValueSome 1 } (pigeonhole 8)
        Assert.Equal(Error SolverError.Unknown, result)
    }

/// Takes CaDiCaL far longer than any of these tests may last.
let private hard = pigeonhole 14

[<Fact>]
let ``a solver that runs past the time limit is killed and reported as timed out`` () =
    task {
        let limit = TimeSpan.FromMilliseconds 300.0
        let clock = Stopwatch.StartNew()
        let! result = refuteWith { config with TimeLimit = limit } hard
        Assert.Equal(Error(SolverError.TimedOut limit), result)
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds 10.0)
    }

[<Fact>]
let ``cancellation is reported as cancelled, not as a time-out`` () =
    task {
        use cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds 300.0)
        let! result = Cadical.refuteAsync config (ObligationId 0u) hard cancellation.Token
        Assert.Equal(Error SolverError.Cancelled, result)
    }

[<Fact>]
let ``a missing solver is reported as not started`` () =
    task {
        match! refuteWith { config with ExecutablePath = "/nonexistent/cadical" } (pigeonhole 2) with
        | Error(SolverError.NotStarted _) -> ()
        | other -> Assert.Fail $"%A{other}"
    }

/// Runs the adapter against a shell script instead of CaDiCaL.
let private refuteWithScript (config: CadicalConfig) (formula: Cnf) (script: string) =
    task {
        let directory = Directory.CreateTempSubdirectory "leana-solver-"

        try
            let path = Path.Combine(directory.FullName, "solver")
            File.WriteAllText(path, $"#!/bin/sh\n{script}\n")
            File.SetUnixFileMode(path, UnixFileMode.UserRead ||| UnixFileMode.UserExecute)
            return! refuteWith { config with ExecutablePath = path } formula
        finally
            directory.Delete true
    }

[<Fact>]
let ``a solver that exits with an error is reported as crashed, with its message`` () =
    task {
        let! result = refuteWithScript config (pigeonhole 2) "echo 'out of luck' >&2; exit 3"
        Assert.Equal(Error(SolverError.Crashed(3, "out of luck\n")), result)
    }

[<Fact>]
let ``a solver killed by a signal is reported as crashed`` () =
    task {
        let segmentationFault = 128 + 11
        let! result = refuteWithScript config (pigeonhole 2) "kill -SEGV $$"
        Assert.Equal(Error(SolverError.Crashed(segmentationFault, "")), result)
    }

[<Fact>]
let ``output that is not a proof is reported as a bad proof`` () =
    task {
        let! result = refuteWithScript config (pigeonhole 2) "echo garbage; exit 20"
        Assert.Equal(Error(SolverError.BadProof(ProofError.UnknownRecord(0, byte 'g'))), result)
    }

[<Fact>]
let ``a claim of unsatisfiability without a proof is reported as a bad proof`` () =
    task {
        let! result = refuteWithScript config (pigeonhole 2) "exit 20"
        Assert.Equal(Error(SolverError.BadProof ProofError.NoEmptyClause), result)
    }

[<Fact>]
let ``a solver that floods its output is stopped at the limit`` () =
    task {
        let config = { config with MaxProofBytes = 100_000 }
        let! result = refuteWithScript config (pigeonhole 2) "while :; do echo aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa; done"
        Assert.Equal(Error(SolverError.OutputTooLarge config.MaxProofBytes), result)
    }

let private findOnPath (name: string) : string =
    (string (Environment.GetEnvironmentVariable "PATH")).Split Path.PathSeparator
    |> Array.map (fun directory -> Path.Combine(directory, name))
    |> Array.find File.Exists

[<Fact>]
let ``CaDiCaL's own RAT steps are refused, because some have no hints`` () =
    task {
        // Bounded variable addition is CaDiCaL's only source of RAT. The script turns it back on.
        let script = $"exec {findOnPath config.ExecutablePath} --factor=1 -q -n --no-status --lrat --binary=true - -"
        let! result = refuteWithScript config (pigeonhole 8) script

        match result with
        | Error(SolverError.BadProof(ProofError.HintlessStep _)) -> ()
        | other -> Assert.Fail $"%A{other}"
    }
