namespace Leana.Codegen.X64

open System.Diagnostics
open System.IO
open System.Threading
open System.Threading.Tasks
open Leana.LLIR

type NativeBuildError =
    | ToolFailed of tool: string * exitCode: int * message: string
    | AuditFailed of path: string * AuditFault list
    | OutputRefused of OutputFault

/// The external LLVM tools the native target needs. This is the only part of the backend that does
/// I/O. Tool names are looked up on PATH, which the pinned Nix shell sets.
module Toolchain =

    [<Literal>]
    let private Linker = "ld.lld"

    [<Literal>]
    let private Disassembler = "llvm-objdump"

    [<Literal>]
    let private ElfReader = "llvm-readelf"

    /// Runs a tool and returns what it printed.
    let run (tool: string) (arguments: string list) (cancel: CancellationToken) : Task<Result<string, NativeBuildError>> =
        task {
            let start = ProcessStartInfo(tool, arguments, RedirectStandardOutput = true, RedirectStandardError = true)
            use child = new Process(StartInfo = start)
            child.Start() |> ignore
            let output = child.StandardOutput.ReadToEndAsync cancel
            let errors = child.StandardError.ReadToEndAsync cancel
            do! child.WaitForExitAsync cancel
            let! output = output
            let! errors = errors

            return
                if child.ExitCode = 0 then
                    Ok output
                else
                    Error(ToolFailed(tool, child.ExitCode, errors.Trim()))
        }

    /// Links one object into a shared library. `-Bsymbolic` binds calls between exported functions
    /// directly, so no jump goes through a table. The empty `-init` and `-fini` stop the linker from having
    /// the loader call functions that happen to be named `_init` and `_fini`.
    let private link (object: string) (library: string) cancel : Task<Result<string, NativeBuildError>> =
        run
            Linker
            [ "-shared"
              "-Bsymbolic"
              "-z"
              "now"
              "-init="
              "-fini="
              "--fatal-warnings"
              "--build-id=none"
              "-o"
              library
              object ]
            cancel

    let private inspectObject functions listing report : AuditFault list =
        CodeAudit.check ObjectFile functions listing @ FileAudit.checkObject report

    let private inspectLibrary (functions: X64FunctionInfo list) listing report : AuditFault list =
        let callsExtern = functions |> List.exists _.CallsExtern

        CodeAudit.check (SharedLibrary(FileAudit.linkageTable report)) functions listing
        @ FileAudit.checkLibrary callsExtern report

    let private audit inspect (functions: X64FunctionInfo list) (path: string) cancel =
        task {
            let! listing = run Disassembler (CodeAudit.objdumpArguments @ [ path ]) cancel
            let! report = run ElfReader (FileAudit.readelfArguments @ [ path ]) cancel

            return
                match listing, report with
                | Ok listing, Ok report ->
                    match inspect functions listing report with
                    | [] -> Ok()
                    | faults -> Error(AuditFailed(path, faults))
                | Error error, _
                | _, Error error -> Error error
        }

    /// The paths of `<name>.o` and `lib<name>.so`, refused before anything is written.
    let private claimOutputs (directory: string) (name: string) : Result<string * string, NativeBuildError> =
        result {
            let! object = OutputFile.claim directory "" name ".o"
            let! library = OutputFile.claim directory "lib" name ".so"
            return object, library
        }
        |> Result.mapError OutputRefused

    let private assemble (program: X64Program) (object: string, library: string) (cancel: CancellationToken) =
        task {
            do! OutputFile.write object program.Object cancel

            match! audit inspectObject program.Functions object cancel with
            | Error error -> return Error error
            | Ok() ->
                match! link object library cancel with
                | Error error -> return Error error
                | Ok _ ->
                    let! audited = audit inspectLibrary program.Functions library cancel
                    return audited |> Result.map (fun () -> library)
        }

    /// Writes `<name>.o`, audits it, links `lib<name>.so` and audits that. Returns the library's path.
    let build
        (program: X64Program)
        (directory: string)
        (name: string)
        (cancel: CancellationToken)
        : Task<Result<string, NativeBuildError>> =
        match claimOutputs directory name with
        | Error error -> Task.FromResult(Error error)
        | Ok outputs -> assemble program outputs cancel
