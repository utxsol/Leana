/// Whole modules: refusals, the lowering metadata, and the object and library passing both audits.
module Leana.Codegen.X64.Tests.CompilerTests

open System.IO
open System.Threading
open Leana.LLIR
open Leana.LLIR.Tests.Fixtures
open Leana.Codegen.X64
open Leana.Codegen.X64.Tests.Scratch
open Xunit

let private named id name (target: Function) : Function =
    { target with
        Id = FunctionId id
        Name = name }

let private internal' (target: Function) : Function = { target with Visibility = Internal }

let private callOf results callee arguments taken returned : Instruction =
    CallDirect
        { Results = results
          Callee = FunctionId callee
          Arguments = arguments
          Cu = cuFrom taken returned }

/// Twelve sums that all stay live across a call, on top of a 4,032-byte stack buffer.
let private pressure: Function =
    let sums = List.init 12 (fun i -> Binary(v (100 + i), Alu64, Mul, use' 0, lit (uint64 i + 3UL)))

    let folds =
        List.init 12 (fun i ->
            let before = if i = 0 then use' 1 else use' (200 + i - 1)
            Binary(v (200 + i), Alu64, Xor, before, use' (100 + i)))

    let body =
        [ StackAlloc(v 20, SlotId 0)
          StackAsRegion(v 21, v 20)
          store64 22 21 (lit 0UL) (use' 0)
          load64 23 24 22 (lit 0UL)
          StackFree(v 24) ]
        @ sums
        @ [ callOf [ v 1 ] 1 [ use' 23 ] Cu 91 ]
        @ folds

    straight [ bv64 ] (Single bv64) body (Return([ use' 211 ], v 91))
    |> withSlots [ slot 0 3840u 16u ]
    |> named 0 "pressure"

let private leaf: Function =
    straight [ bv64 ] (Single bv64) [ Binary(v 1, Alu64, UDivNz, use' 0, lit 7UL) ] (ret [ use' 1 ])
    |> named 1 "leaf"

let private trapping: Function =
    func
        2
        [ bv64 ]
        (Single bv64)
        [ block 0 [ param 0 bv64; param Cu CuToken ] [] (BranchIf(when64 Eq (use' 0) (lit 0UL), goto 1 [ use' Cu ], goto 2 [ use' Cu ]))
          block 1 [ param 91 CuToken ] [] (TrapAbort 1u)
          block 2 [ param 92 CuToken ] [] (Return([ use' 0 ], v 92)) ]
    |> named 2 "trapping"

let private constants: RodataSymbol =
    { Id = RodataId 0
      Name = "table"
      Offset = 8u
      Align = 8u
      Bytes = [ 1uy .. 16uy ] }

let private readsConstant: Function =
    let view =
        RegionFromRodata
            { Region = v 1
              Symbol = RodataId 0
              Start = 8u
              Length = 8u }

    straight [ bv64 ] (Single bv64) [ view; load64 2 3 1 (lit 0UL); RodataRelease(v 3) ] (ret [ use' 2 ])
    |> named 3 "reads_constant"

let private sample: Module =
    { moduleOf [ pressure; internal' leaf; trapping; readsConstant ] with
        Rodata = [ constants ] }

[<Fact>]
let ``the object and the linked library pass the structural audit`` () =
    withDirectory (fun directory ->
        task {
            let program = compiled sample
            let! library = Toolchain.build program directory "sample" CancellationToken.None
            Assert.True(File.Exists(orFail library))
        })

[<Fact>]
let ``metadata states each function's place, frame and traps`` () =
    let program = compiled sample
    let find name = program.Functions |> List.find (fun info -> info.Name = name)
    Assert.All(program.Functions, (fun info -> Assert.Equal(0, info.TextOffset % 16)))
    Assert.All(program.Functions, (fun info -> Assert.Equal(0u, info.FrameBytes % 16u)))
    Assert.InRange((find "pressure").FrameBytes, 3840u, 4096u)
    Assert.True (find "trapping").CanTrap
    Assert.False (find "leaf").CanTrap

let private symbolsOf (llir: Module) =
    withDirectory (fun directory ->
        task {
            let path = Path.Combine(directory, "sample.o")
            do! File.WriteAllBytesAsync(path, (compiled llir).Object)
            let! symbols = tool "llvm-readelf" [ "--symbols"; "--relocations"; "--wide"; path ]
            return symbols.Split '\n' |> List.ofArray
        })

[<Fact>]
let ``internal functions are local, exported ones global, constants relative`` () =
    task {
        let! lines = symbolsOf sample
        let has (parts: string list) = lines |> List.exists (fun line -> parts |> List.forall line.Contains)
        Assert.True(has [ "FUNC"; "LOCAL"; "leaf" ])
        Assert.True(has [ "FUNC"; "GLOBAL"; "pressure" ])
        Assert.True(has [ "R_X86_64_PC32"; ".rodata.0 + 4" ])
        Assert.False(has [ "R_X86_64_PLT32" ])
    }

[<Fact>]
let ``calls to exported functions go through a PLT32 relocation`` () =
    task {
        let! lines = symbolsOf (moduleOf [ pressure; leaf ])
        Assert.Contains(lines, (fun line -> line.Contains "R_X86_64_PLT32" && line.Contains "leaf - 4"))
    }

let private rejects expected (llir: Module) =
    match X64Compiler.compile (planned llir) with
    | Error error -> Assert.Equal(expected, error)
    | Ok _ -> Assert.Fail $"expected {expected}"

[<Fact>]
let ``syscalls are refused because no host shim is specified`` () =
    let log =
        SyscallStatic
            { Result = v 1
              RegionsOut = []
              Syscall = SolLogComputeUnits
              Arguments = []
              Cu = cuFrom Cu 91 }

    let target = straight [ bv64 ] (Single bv64) [ log ] (Return([ use' 0 ], v 91))
    rejects (SyscallWithoutHostShim(FunctionId 0, SolLogComputeUnits)) (moduleOf [ target ])

[<Fact>]
let ``saved registers and spills must fit the declared frame`` () =
    let cramp (target: Function) =
        { target with
            Frame = (withSlots target.Frame.Slots target).Frame }

    let ready = (planned (moduleOf [ pressure; leaf ])).Module

    let cramped =
        { ready with
            Functions = List.map cramp ready.Functions }

    match Validator.validate cramped |> orFail |> X64Compiler.compile with
    | Error(FrameBudgetExceeded(FunctionId 0, needed, 0u)) -> Assert.True(needed > 40u)
    | other -> Assert.Fail $"{Result.map ignore other}"

// ---- Names the linker or loader treats specially ----

[<Theory>]
[<InlineData("_init")>]
[<InlineData("_fini")>]
[<InlineData("_GLOBAL_OFFSET_TABLE_")>]
let ``names with a meaning to the linker are refused`` (name: string) =
    rejects (ReservedSymbolName name) (moduleOf [ named 0 name leaf ])

/// Gives a function another name of the same length behind the compiler's back.
let private renamed (before: string) (after: string) (program: X64Program) : X64Program =
    let latin = System.Text.Encoding.Latin1

    { Object = latin.GetString(program.Object).Replace(before, after) |> latin.GetBytes
      Functions =
        program.Functions
        |> List.map (fun info ->
            { info with
                Name = info.Name.Replace(before, after) }) }

[<Theory>]
[<InlineData("_init")>]
[<InlineData("_fini")>]
let ``the linker is told not to run a function because of its name`` (name: string) =
    withDirectory (fun directory ->
        task {
            let program = compiled (moduleOf [ named 0 "other" leaf ]) |> renamed "other" name
            let! library = Toolchain.build program directory "sample" CancellationToken.None
            let! symbols = tool "llvm-readelf" [ "--dyn-syms"; orFail library ]
            Assert.Contains(name, symbols)
        })

let private callsSymbol (symbol: string) : Module =
    let call =
        ExternCCall
            { Result = v 1
              Symbol = symbol
              Arguments = [ use' 0 ]
              Cu = cuFrom Cu 91 }

    { moduleOf [ straight [ bv64 ] (Single bv64) [ call ] (Return([ use' 1 ], v 91)) ] with
        Profile = NativeX64Ext
        ExternSymbols = [ symbol ] }

let private buildCalling (symbol: string) =
    withDirectory (fun directory ->
        Toolchain.build (compiled (callsSymbol symbol)) directory "sample" CancellationToken.None)

[<Fact>]
let ``a call to an external function goes through its linkage entry`` () =
    task {
        let! built = buildCalling "labs"
        orFail built |> ignore
    }

/// The linker defines these itself, as addresses of data or of the end of the code.
[<Theory>]
[<InlineData("_DYNAMIC")>]
[<InlineData("_GLOBAL_OFFSET_TABLE_")>]
[<InlineData("__ehdr_start")>]
[<InlineData("_end")>]
[<InlineData("_etext")>]
[<InlineData("__bss_start")>]
let ``a call to something that is not a function is refused`` (symbol: string) =
    task {
        match! buildCalling symbol with
        | Error(AuditFailed(_, [ CallTargetNotAFunction _ ])) -> ()
        | other -> Assert.Fail $"{other}"
    }

// ---- Output containment ----

/// Every file and directory under `root`, hidden ones too.
let private listing (root: string) : string list =
    let options = EnumerationOptions(RecurseSubdirectories = true, AttributesToSkip = FileAttributes.None)

    Directory.GetFileSystemEntries(root, "*", options)
    |> Seq.map (fun path -> Path.GetRelativePath(root, path))
    |> Seq.sort
    |> List.ofSeq

/// Runs `body` with an output directory two levels down in a directory of its own.
let private withNestedOutput (body: string -> string -> System.Threading.Tasks.Task<unit>) =
    withDirectory (fun sandbox ->
        task {
            let output = Directory.CreateDirectory(Path.Combine(sandbox, "outer", "out")).FullName
            do! body sandbox output
        })

let private buildInto (output: string) (name: string) =
    Toolchain.build (compiled sample) output name CancellationToken.None

[<Fact>]
let ``an output name that could leave the directory writes nothing`` () =
    withNestedOutput (fun sandbox output ->
        task {
            // Exists, so that only the refusal stops a write into it.
            Directory.CreateDirectory(Path.Combine(output, "nested")) |> ignore
            let before = listing sandbox
            let absolute = Path.Combine(sandbox, "escaped")
            let tooLong = System.String('a', Limits.MaxModuleNameLength + 1)

            for name in
                [ "../escaped"; "../../escaped"; absolute; "nested/escaped"; "nested\\escaped"; "."; ".."; ""; "9lives"; tooLong ] do
                let! built = buildInto output name
                Assert.Equal(Error(OutputRefused(UnsafeOutputName name)), built)
                Assert.Equal<string list>(before, listing sandbox)
        })

[<Theory>]
[<InlineData("sample.o")>]
[<InlineData("libsample.so")>]
let ``a link or a directory where an output goes is refused`` (child: string) =
    withNestedOutput (fun sandbox output ->
        task {
            let victim, path = Path.Combine(sandbox, "victim"), Path.Combine(output, child)
            do! File.WriteAllTextAsync(victim, "untouched")

            let obstacles: (unit -> unit) list =
                [ fun () -> File.CreateSymbolicLink(path, victim) |> ignore
                  fun () -> File.CreateSymbolicLink(path, victim + "-absent") |> ignore
                  fun () -> Directory.CreateDirectory path |> ignore ]

            for place in obstacles do
                place ()
                let! built = buildInto output "sample"
                Assert.Equal(Error(OutputRefused(OutputIsNotAFile path)), built)
                Assert.Equal("untouched", File.ReadAllText victim)
                Assert.DoesNotContain("victim-absent", listing sandbox)

                if Directory.Exists path then
                    Directory.Delete path
                else
                    File.Delete path
        })

[<Fact>]
let ``the files of an earlier build are replaced`` () =
    withNestedOutput (fun _ output ->
        task {
            let! first = buildInto output "sample"
            let! second = buildInto output "sample"
            Assert.Equal(Ok(orFail first), Result.mapError string second)
        })
