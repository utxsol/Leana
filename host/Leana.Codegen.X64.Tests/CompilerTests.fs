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
