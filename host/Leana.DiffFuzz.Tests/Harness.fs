/// Runs modules on both targets and compares the results with values computed in the test.
module Leana.DiffFuzz.Tests.Harness

open System
open System.IO
open System.Threading
open System.Threading.Tasks
open Leana.LLIR
open Leana.DiffFuzz
open Xunit

/// A missing tool fails the test. It never skips it.
let private required (variable: string) : string =
    match Environment.GetEnvironmentVariable variable |> Option.ofObj with
    | Some value when File.Exists value -> value
    | Some value -> failwith $"{variable} names no file: '{value}'"
    | None -> failwith $"{variable} is not set; run host/Leana.DiffFuzz/gate.sh"

let config () : RunnerConfig =
    required "LEANA_LITESVM_RUNNER" |> ignore

    match Runners.tryFromEnvironment () with
    | ValueSome config -> config
    | ValueNone -> failwith "the runner's path was refused"

/// leana-verify with the extracted kernel, plain and under ASan and UBSan.
let verifiers () : string list =
    [ required "LEANA_VERIFY"; required "LEANA_VERIFY_SANITIZED" ]

let orFail (outcome: Result<'T, 'E>) : 'T =
    match outcome with
    | Ok value -> value
    | Error error -> failwith $"{error}"

/// Runs `body` in a fresh directory and deletes it afterwards.
let withDirectory (body: string -> Task<'T>) : Task<'T> =
    task {
        let directory = Directory.CreateTempSubdirectory "leana-diff-"

        try
            return! body directory.FullName
        finally
            directory.Delete true
    }

let validated (llir: Module) : ValidatedModule =
    Planner.plan llir |> Result.bind Validator.validate |> orFail

let buildValidated (directory: string) (program: ValidatedModule) : Task<DualBuild> =
    task {
        let! built = DualTarget.build directory program CancellationToken.None
        return orFail built
    }

let build (directory: string) (llir: Module) : Task<DualBuild> = buildValidated directory (validated llir)

let private run (program: ValidatedModule) (accounts: byte array list) : Task<DualRun list> =
    withDirectory (fun directory ->
        task {
            let! built = buildValidated directory program
            let! runs = DualTarget.run (config ()) built accounts CancellationToken.None
            return orFail runs
        })

/// How a run must end, worked out without either backend.
type Expected =
    | Data of byte array
    | Status of uint64
    | Abort

let private meets (expected: Expected) (reply: SvmReply) : bool =
    match expected, reply with
    | Data data, SvmReturnedZero(_, actual) -> data = actual
    | Status status, SvmReturnedCode(_, code) -> status = code
    | Abort, SvmAborted _ -> true
    | (Data _ | Status _ | Abort), _ -> false

/// Requires that both targets agree on every account, and that they agree on the expected result.
let agreeValidated (program: ValidatedModule) (cases: (byte array * Expected) list) : Task<unit> =
    task {
        let name = program.Module.Name
        let! runs = run program (List.map fst cases)

        for (_, expected), outcome in List.zip cases runs do
            if not outcome.Divergences.IsEmpty then
                Assert.Fail $"{name} on {Convert.ToHexString outcome.Account}: {outcome.Divergences}"

            for reply in [ outcome.Svm.Interpreter; outcome.Svm.Jit ] do
                if not (meets expected reply) then
                    Assert.Fail $"{name} on {Convert.ToHexString outcome.Account}: expected {expected}, got {reply}"
    }

/// The same for LLIR that still needs frames and claims.
let agree (llir: Module) (cases: (byte array * Expected) list) : Task<unit> = agreeValidated (validated llir) cases

let words (values: uint64 list) : byte array =
    values |> List.map LittleEndian.bytes64 |> Array.concat

/// The account of a program made by `Programs.computing`, and what must be in it afterwards.
let computes (inputs: uint64 list) (outputs: uint64 list) : byte array * Expected =
    words (inputs @ List.map (fun _ -> 0UL) outputs), Data(words (inputs @ outputs))
