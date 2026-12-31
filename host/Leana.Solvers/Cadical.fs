namespace Leana.Solvers

open System
open System.Diagnostics
open System.IO
open System.Threading
open System.Threading.Tasks

type CadicalConfig =
    {
        /// A path, or a name to look up on `PATH`.
        ExecutablePath: string
        /// Wall-clock limit for one call. The process is killed when it passes.
        TimeLimit: TimeSpan
        /// Makes CaDiCaL give up after this many conflicts, which is repeatable where time is not.
        ConflictLimit: int voption
        /// Largest binary proof to accept. The process is killed when it writes more.
        MaxProofBytes: int
        /// How much of the solver's error output to keep for `Crashed`.
        MaxErrorCharacters: int
    }

module CadicalConfig =

    let defaults: CadicalConfig =
        { ExecutablePath = "cadical"
          TimeLimit = TimeSpan.FromSeconds 30.0
          ConflictLimit = ValueNone
          MaxProofBytes = 67_108_864
          MaxErrorCharacters = 4_096 }

/// Why a solver call produced no obligation.
[<RequireQualifiedAccess>]
type SolverError =
    /// The formula has a model, so the goal it encodes is false.
    | Satisfiable
    /// The solver gave up, for example at its conflict limit.
    | Unknown
    | TimedOut of limit: TimeSpan
    | Cancelled
    | NotStarted of reason: string
    /// The solver ended with an exit code that is not an answer. Signals appear as 128 plus their number.
    | Crashed of exitCode: int * errorOutput: string
    | OutputTooLarge of limitBytes: int
    /// The solver claimed "unsatisfiable" but its proof is unusable.
    | BadProof of ProofError

/// Runs CaDiCaL as a separate, untrusted process.
module Cadical =

    [<Literal>]
    let private SatisfiableExit = 10

    [<Literal>]
    let private UnsatisfiableExit = 20

    [<Literal>]
    let private UnknownExit = 0

    [<Literal>]
    let private BufferSize = 81_920

    [<RequireQualifiedAccess>]
    type private Finished =
        | Exited of code: int * output: byte[] * errors: string
        | TooMuchOutput

    /// Quiet, with nothing but the binary proof on standard output, and the formula on standard input.
    ///
    /// `.kcert` section 5 requires `--factor=0`. Bounded variable addition is the one technique in CaDiCaL 3.0.1
    /// that writes RAT steps, and those that introduce a fresh variable have no hints, which the format cannot express.
    let private arguments (config: CadicalConfig) : string list =
        [ "-q"; "-n"; "--no-status"; "--lrat"; "--binary=true"; "--factor=0" ]
        @ (match config.ConflictLimit with
           | ValueSome limit -> [ "-c"; string limit ]
           | ValueNone -> [])
        @ [ "-"; "-" ]

    let private startInfo (config: CadicalConfig) : ProcessStartInfo =
        let info = ProcessStartInfo(config.ExecutablePath, arguments config)
        info.UseShellExecute <- false
        info.RedirectStandardInput <- true
        info.RedirectStandardOutput <- true
        info.RedirectStandardError <- true
        info.Environment.Clear()
        info

    let private start (config: CadicalConfig) : Result<Process, SolverError> =
        try
            match Process.Start(startInfo config) |> Option.ofObj with
            | Some solver -> Ok solver
            | None -> Error(SolverError.NotStarted "no process was created")
        with :? ComponentModel.Win32Exception as error ->
            Error(SolverError.NotStarted error.Message)

    let private sendFormula (solver: Process) (formula: Cnf) (cancellation: CancellationToken) : Task<unit> =
        task {
            try
                use input = solver.StandardInput
                do! input.WriteAsync((Cnf.toDimacs formula).AsMemory(), cancellation)
            with :? IOException ->
                // The solver stopped reading. Its exit code says why.
                ()
        }

    let private readProof (solver: Process) (limit: int) (cancellation: CancellationToken) : Task<byte[] voption> =
        task {
            let source = solver.StandardOutput.BaseStream
            use proof = new MemoryStream()
            let buffer = Array.zeroCreate<byte> BufferSize
            let! first = source.ReadAsync(buffer.AsMemory(), cancellation)
            let mutable count = first

            while count > 0 && proof.Length + int64 count <= int64 limit do
                proof.Write(buffer, 0, count)
                let! next = source.ReadAsync(buffer.AsMemory(), cancellation)
                count <- next

            return if count > 0 then ValueNone else ValueSome(proof.ToArray())
        }

    /// Keeps the start of the error output and discards the rest, so the solver never blocks on it.
    let private readErrors (solver: Process) (limit: int) (cancellation: CancellationToken) : Task<string> =
        task {
            let kept = Array.zeroCreate<char> limit
            let! length = solver.StandardError.ReadBlockAsync(kept.AsMemory(), cancellation)
            do! solver.StandardError.BaseStream.CopyToAsync(Stream.Null, cancellation)
            return String(kept, 0, length)
        }

    let private converse (config: CadicalConfig) (solver: Process) formula cancellation : Task<Finished> =
        task {
            let sending = sendFormula solver formula cancellation
            let errors = readErrors solver config.MaxErrorCharacters cancellation

            match! readProof solver config.MaxProofBytes cancellation with
            | ValueNone -> return Finished.TooMuchOutput
            | ValueSome output ->
                do! sending
                let! errors = errors
                do! solver.WaitForExitAsync cancellation
                return Finished.Exited(solver.ExitCode, output, errors)
        }

    let private interpret (config: CadicalConfig) obligation formula (finished: Finished) =
        match finished with
        | Finished.TooMuchOutput -> Error(SolverError.OutputTooLarge config.MaxProofBytes)
        | Finished.Exited(UnsatisfiableExit, proof, _) ->
            BinaryLrat.parse proof
            |> Result.bind (LratObligation.create obligation formula)
            |> Result.mapError SolverError.BadProof
        | Finished.Exited(SatisfiableExit, _, _) -> Error SolverError.Satisfiable
        | Finished.Exited(UnknownExit, _, _) -> Error SolverError.Unknown
        | Finished.Exited(code, _, errors) -> Error(SolverError.Crashed(code, errors))

    let private stop (solver: Process) : unit =
        if not solver.HasExited then
            solver.Kill(entireProcessTree = true)

    let private solve (config: CadicalConfig) obligation formula (cancellation: CancellationToken) =
        task {
            match start config with
            | Error error -> return Error error
            | Ok started ->
                use solver = started
                use limit = CancellationTokenSource.CreateLinkedTokenSource cancellation
                limit.CancelAfter config.TimeLimit

                try
                    try
                        let! finished = converse config solver formula limit.Token
                        return interpret config obligation formula finished
                    with :? OperationCanceledException ->
                        if cancellation.IsCancellationRequested then
                            return Error SolverError.Cancelled
                        else
                            return Error(SolverError.TimedOut config.TimeLimit)
                finally
                    stop solver
        }

    /// CaDiCaL writes no proof when the formula already contains the empty clause, so this supplies the one step needed.
    let private proofFromEmptyClause (formula: Cnf) : LratStep list voption =
        let clauses = Cnf.clauses formula

        match List.tryFindIndex List.isEmpty clauses with
        | Some index ->
            let hint = LratHint.Rup(uint32 index + 1u)
            ValueSome [ LratStep.AddClause(uint32 clauses.Length + 1u, [], [ hint ]) ]
        | None -> ValueNone

    /// Asks CaDiCaL to refute a formula and returns the `.kcert` Section 3 obligation block.
    /// The block is a claim, not a fact: the kernel has to check it.
    let refuteAsync
        (config: CadicalConfig)
        (obligation: ObligationId)
        (formula: Cnf)
        (cancellation: CancellationToken)
        : Task<Result<uint32[], SolverError>> =
        match proofFromEmptyClause formula with
        | ValueSome proof ->
            LratObligation.create obligation formula proof
            |> Result.mapError SolverError.BadProof
            |> Task.FromResult
        | ValueNone -> solve config obligation formula cancellation
