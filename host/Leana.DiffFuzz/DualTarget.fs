namespace Leana.DiffFuzz

open System.IO
open System.Threading
open System.Threading.Tasks
open Leana.LLIR
open Leana.Codegen.SBPF
open Leana.Codegen.X64

/// One PORTABLE_DUAL program, compiled by both backends into files.
type DualBuild =
    { Constants: RodataSymbol list
      Sbpf: SbpfProgram
      X64: X64Program
      SbpfFile: string
      NativeLibrary: string
      /// The length of the input region the entry declares.
      RegionBytes: uint32 }

type DualError =
    | SbpfRefused of SbpfError
    | X64Refused of X64Error
    | NativeBuildFailed of NativeBuildError
    | SbpfOutputRefused of OutputFault
    /// The entry must have the exported signature `Region -> Pair(bv64, Region)`: the native host
    /// calls every program through one delegate.
    /// needs one fixed shape for every program.
    | EntryShapeUnsupported
    /// The entry's region reaches past the end of the input of an account this small.
    | AccountTooSmall of dataBytes: int * regionBytes: uint32
    | RunnerFailed of RunnerError
    | LiteSvmRejected of reason: string

/// What both targets did with one account content.
type DualRun =
    { Account: byte array
      Svm: SvmRun
      Native: NativeReply
      Divergences: Divergence list }

/// Runs the same LLIR on LiteSVM and natively over the same input bytes
/// (docs/LX64-ABI.md section 6, "Cross-Architecture Parity Gate").
module DualTarget =

    let private entryRegion (llir: Module) : Result<uint32, DualError> =
        match llir.Functions |> List.tryFind (fun func -> func.Name = EntryPoint.Symbol) with
        | Some { Visibility = ExportedEntrypoint
                 Parameters = [ Region region ]
                 Returns = Pair(Scalar Bits64, Region _) } -> Ok region.Length
        | Some _
        | None -> Error EntryShapeUnsupported

    let private writeSbpf
        (directory: string)
        (name: string)
        (sbpf: SbpfProgram)
        (cancel: CancellationToken)
        : Task<Result<string, DualError>> =
        task {
            match OutputFile.claim directory "" name ".sbpf.so" with
            | Error fault -> return Error(SbpfOutputRefused fault)
            | Ok path ->
                do! OutputFile.write path sbpf.Elf cancel
                return Ok path
        }

    /// Compiles a module with both backends and writes the programs into
    /// `directory`, named after the module. The paths in the result are fully qualified.
    let build (directory: string) (validated: ValidatedModule) (cancel: CancellationToken) : Task<Result<DualBuild, DualError>> =
        let llir = validated.Module
        let directory = Path.GetFullPath directory

        let compiled =
            result {
                let! region = entryRegion llir
                let! sbpf = SbpfCompiler.compile validated EntryPoint.Symbol |> Result.mapError SbpfRefused
                let! x64 = X64Compiler.compile validated |> Result.mapError X64Refused
                return region, sbpf, x64
            }

        task {
            match compiled with
            | Error error -> return Error error
            | Ok(region, sbpf, x64) ->
                match! writeSbpf directory llir.Name sbpf cancel with
                | Error error -> return Error error
                | Ok sbpfFile ->
                    let! library = Toolchain.build x64 directory llir.Name cancel

                    return
                        library
                        |> Result.mapError NativeBuildFailed
                        |> Result.map (fun library ->
                            { Constants = llir.Rodata
                              Sbpf = sbpf
                              X64 = x64
                              SbpfFile = sbpfFile
                              NativeLibrary = library
                              RegionBytes = region })
        }

    let private requireCovered (build: DualBuild) (account: byte array, input: byte array) : Result<unit, DualError> =
        Results.require
            (uint64 build.RegionBytes <= uint64 input.Length)
            (AccountTooSmall(account.Length, build.RegionBytes))

    let private pairUp (build: DualBuild) accounts inputs svm native : DualRun list =
        List.zip3 accounts inputs (List.zip svm native)
        |> List.map (fun (account, input, (svm, native)) ->
            { Account = account
              Svm = svm
              Native = native
              Divergences = Comparison.compare build.Sbpf.WorstCaseCu input svm native })

    /// Runs both programs over each account content, the sBPF one interpreted and compiled, and
    /// compares the three results.
    let run
        (config: RunnerConfig)
        (build: DualBuild)
        (accounts: byte array list)
        (cancel: CancellationToken)
        : Task<Result<DualRun list, DualError>> =
        task {
            let inputs = accounts |> List.map SealevelInput.build

            match Results.iter (requireCovered build) (List.zip accounts inputs) with
            | Error error -> return Error error
            | Ok() ->
                let! svm = Runners.runSvm config build.SbpfFile accounts cancel
                let! native = Runners.runNative config build.NativeLibrary inputs cancel

                return
                    match svm, native with
                    | Error error, _
                    | _, Error error -> Error(RunnerFailed error)
                    | Ok(ProgramRejected reason), Ok _ -> Error(LiteSvmRejected reason)
                    | Ok(ProgramRan svm), Ok native -> Ok(pairUp build accounts inputs svm native)
        }
