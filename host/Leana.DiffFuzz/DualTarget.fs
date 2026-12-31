namespace Leana.DiffFuzz

open System.IO
open System.Threading
open System.Threading.Tasks
open Leana.LLIR
open Leana.Codegen.SBPF
open Leana.Codegen.X64
open Leana.DiffFuzz.Interop

/// One PORTABLE_DUAL program, compiled by both backends into files.
type DualBuild =
    { Sbpf: SbpfProgram
      X64: X64Program
      SbpfFile: string
      NativeLibrary: string
      /// The length of the input region the entry declares.
      RegionBytes: uint32 }

type DualError =
    | InvalidModule of ValidationError
    | SbpfRefused of SbpfError
    | X64Refused of X64Error
    | NativeBuildFailed of NativeBuildError
    /// The entry must have the exported signature `Region -> Pair(bv64, Region)`: `LibraryImport`
    /// needs one fixed shape for every program.
    | EntryShapeUnsupported
    /// The entry's region reaches past the end of an account this small.
    | AccountTooSmall of dataBytes: int * regionBytes: uint32
    | RunnerFailed of RunnerError
    | LiteSvmRejected of reason: string

/// What both targets did with one account content.
type DualRun =
    { Account: byte array
      Svm: SvmReply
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

    /// Compiles a module, whose claims must already be filled in, and writes both programs into
    /// `directory`.
    let build (directory: string) (llir: Module) (cancel: CancellationToken) : Task<Result<DualBuild, DualError>> =
        let compiled =
            result {
                let! region = entryRegion llir
                let! validated = Validator.validate llir |> Result.mapError InvalidModule
                let! sbpf = SbpfCompiler.compile validated EntryPoint.Symbol |> Result.mapError SbpfRefused
                let! x64 = X64Compiler.compile validated |> Result.mapError X64Refused
                return region, sbpf, x64
            }

        task {
            match compiled with
            | Error error -> return Error error
            | Ok(region, sbpf, x64) ->
                let sbpfFile = Path.Combine(directory, $"{llir.Name}.sbpf.so")
                do! File.WriteAllBytesAsync(sbpfFile, sbpf.Elf, cancel)
                let! library = Toolchain.build x64 directory llir.Name cancel

                return
                    library
                    |> Result.mapError NativeBuildFailed
                    |> Result.map (fun library ->
                        { Sbpf = sbpf
                          X64 = x64
                          SbpfFile = sbpfFile
                          NativeLibrary = library
                          RegionBytes = region })
        }

    let private requireCovered (build: DualBuild) (account: byte array) : Result<unit, DualError> =
        let covered = uint64 build.RegionBytes <= uint64 (SealevelInput.DataOffset + account.Length)
        Results.require covered (AccountTooSmall(account.Length, build.RegionBytes))

    let private pairUp (build: DualBuild) accounts inputs svm native : DualRun list =
        List.zip3 accounts inputs (List.zip svm native)
        |> List.map (fun (account, input, (svm, native)) ->
            { Account = account
              Svm = svm
              Native = native
              Divergences = Comparison.compare build.Sbpf.WorstCaseCu input svm native })

    /// Runs both programs over each account content and compares them.
    let run
        (config: RunnerConfig)
        (build: DualBuild)
        (accounts: byte array list)
        (cancel: CancellationToken)
        : Task<Result<DualRun list, DualError>> =
        task {
            match Results.iter (requireCovered build) accounts with
            | Error error -> return Error error
            | Ok() ->
                let inputs = accounts |> List.map SealevelInput.build
                let! svm = Runners.runSvm config build.SbpfFile accounts cancel
                let! native = Runners.runNative config build.NativeLibrary inputs cancel

                return
                    match svm, native with
                    | Error error, _
                    | _, Error error -> Error(RunnerFailed error)
                    | Ok(ProgramRejected reason), Ok _ -> Error(LiteSvmRejected reason)
                    | Ok(ProgramRan svm), Ok native -> Ok(pairUp build accounts inputs svm native)
        }
