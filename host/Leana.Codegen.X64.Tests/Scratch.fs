/// Temporary directories and tool runs for tests.
module Leana.Codegen.X64.Tests.Scratch

open System.IO
open System.Threading
open System.Threading.Tasks
open Leana.LLIR
open Leana.Codegen.X64

/// Runs `body` in a fresh directory and deletes it afterwards.
let withDirectory (body: string -> Task<'T>) : Task<'T> =
    task {
        let directory = Directory.CreateTempSubdirectory "leana-x64-"

        try
            return! body directory.FullName
        finally
            directory.Delete true
    }

let orFail (outcome: Result<'T, 'E>) : 'T =
    match outcome with
    | Ok value -> value
    | Error error -> failwith $"{error}"

let tool (name: string) (arguments: string list) : Task<string> =
    task {
        let! output = Toolchain.run name arguments CancellationToken.None
        return orFail output
    }

let planned (llir: Module) : ValidatedModule =
    Planner.plan llir |> Result.bind Validator.validate |> orFail

let compiled (llir: Module) : X64Program = X64Compiler.compile (planned llir) |> orFail
