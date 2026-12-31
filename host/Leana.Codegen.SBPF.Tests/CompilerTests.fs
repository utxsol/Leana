/// Whole-module compilation: refusals, exact small encodings and hand-computed CU figures.
module Leana.Codegen.SBPF.Tests.CompilerTests

open Leana.LLIR
open Leana.LLIR.Tests.Fixtures
open Leana.Codegen.SBPF
open Xunit

let private planned (llir: Module) : ValidatedModule =
    match Planner.plan llir |> Result.bind Validator.validate with
    | Ok validated -> validated
    | Error error -> failwith $"{error}"

let private compile (llir: Module) = SbpfCompiler.compile (planned llir) "f0"

let private compiled (llir: Module) : SbpfProgram =
    match compile llir with
    | Ok program -> program
    | Error error -> failwith $"{error}"

let private rejects expected (llir: Module) =
    match compile llir with
    | Error error -> Assert.Equal(expected, error)
    | Ok _ -> Assert.Fail $"expected {expected}"

let private entryReturns: ReturnType = Pair(bv64, rw64)

/// An entry over a 64-byte input region that returns 0 after `instructions`.
let private entry instructions region cu : Function =
    straight [ rw64 ] entryReturns instructions (Return([ lit 0UL; use' region ], v cu))

let private decoded (program: SbpfProgram) : Slot list =
    program.Text
    |> Array.chunkBySize Isa.SlotBytes
    |> Array.map (System.BitConverter.ToUInt64 >> Isa.decode)
    |> Array.toList

[<Fact>]
let ``the smallest entry is two instructions and two units`` () =
    let program = compiled (moduleOf [ entry [] 0 Cu ])
    Assert.Equal<byte array>([| 0xB7uy; 0uy; 0uy; 0uy; 0uy; 0uy; 0uy; 0uy; 0x95uy; 0uy; 0uy; 0uy; 0uy; 0uy; 0uy; 0uy |], program.Text)
    Assert.Equal(2UL, program.WorstCaseCu)
    Assert.Empty program.Rodata

[<Fact>]
let ``lddw counts one unit although it fills two slots`` () =
    let wide = 0x1122334455667788UL
    let program = compiled (moduleOf [ entry [ store64 1 0 (lit 0UL) (lit wide) ] 1 Cu ])
    Assert.Equal(5, program.Text.Length / Isa.SlotBytes)
    Assert.Equal(4UL, program.WorstCaseCu)

[<Theory>]
[<InlineData(0UL, 0)>]
[<InlineData(63UL, 63)>]
[<InlineData(64UL, 0)>]
[<InlineData(65UL, 1)>]
[<InlineData(255UL, 63)>]
let ``a literal shift count is masked before it is encoded`` (count: uint64, encoded: int) =
    let body =
        [ load64 1 2 0 (lit 0UL)
          Binary(v 3, Alu64, Shl, use' 1, lit count)
          store64 4 2 (lit 0UL) (use' 3) ]

    let shifts = compiled (moduleOf [ entry body 4 Cu ]) |> decoded |> List.filter (fun slot -> slot.Opcode = 0x67uy)
    Assert.Equal<int list>([ encoded ], shifts |> List.map _.Immediate)

[<Fact>]
let ``add32 sub32 and mul32 are followed by a zero extension`` () =
    for operator, opcode in [ Add, 0x04uy; Sub, 0x14uy; Mul, 0x24uy ] do
        let narrow region result : Instruction =
            RegionLoad
                { Result = v result
                  RegionOut = v region
                  Region = v 0
                  Offset = lit 0UL
                  Width = Bits32 }

        let body =
            [ narrow 2 1
              Binary(v 3, Alu32, operator, use' 1, lit 3UL)
              ZeroExtend(v 4, v 3)
              store64 5 2 (lit 0UL) (use' 4) ]

        let slots = compiled (moduleOf [ entry body 5 Cu ]) |> decoded
        let position = slots |> List.findIndex (fun slot -> slot.Opcode = opcode)
        let following = slots[position + 1]
        Assert.Equal(0xBCuy, following.Opcode)
        Assert.Equal(following.Destination, following.Source)
        Assert.Equal(slots[position].Destination, following.Destination)

[<Fact>]
let ``a counted loop costs its passes plus one header`` () =
    let latch =
        BranchLoopBack
            { MaxTrips = 1000u
              Condition = when64 ULt (use' 6) (lit 1000UL)
              Header = goto 1 [ use' 6; use' 7; use' 8 ]
              Exit = goto 3 [ use' 7; use' 8 ] }

    let loop =
        func
            0
            [ rw64 ]
            entryReturns
            [ block 0 [ param 0 rw64; param 1 CuToken ] [] (Branch(goto 1 [ lit 0UL; use' 0; use' 1 ]))
              block 1 [ param 2 bv64; param 3 rw64; param 4 CuToken ] [] (Branch(goto 2 [ use' 3; use' 4 ]))
              block 2 [ param 7 rw64; param 8 CuToken ] [ Binary(v 6, Alu64, Add, use' 2, lit 1UL) ] latch
              block 3 [ param 9 rw64; param 10 CuToken ] [] (Return([ lit 0UL; use' 9 ], v 10)) ]

    let program = compiled (moduleOf [ loop ])
    let bound = Assert.Single program.Loops
    Assert.Equal(1000u, bound.MaxTrips)
    // The whole loop is one basic block for pricing, so header and pass cost the same.
    let perPass = uint64 (bound.BackEdgePc - bound.HeaderPc)
    Assert.InRange(program.WorstCaseCu, 1000UL * (perPass - 3UL), 1002UL * (perPass + 1UL) + 10UL)

[<Fact>]
let ``a syscall adds its metered cost`` () =
    let fill length =
        MemSet
            { DestinationOut = v 1
              Destination = v 0
              Fill = lit 7UL
              Length = length
              Cu = cuFrom Cu 91 }

    let program = compiled (moduleOf [ entry [ fill 64u ] 1 91 ])
    // Region already in r1: value, length, call, 10 metered, r0 and exit. The region moves first.
    Assert.Equal(Syscalls.mask SolMemset, program.SyscallMask)
    Assert.Equal(uint64 (program.Text.Length / Isa.SlotBytes) + 10UL, program.WorstCaseCu)

[<Fact>]
let ``an internal call adds the callee's cost`` () =
    let leaf =
        { straight [ bv64 ] (Single bv64) [] (ret [ use' 0 ]) with
            Id = FunctionId 1
            Name = "leaf" }

    let call =
        CallDirect
            { Results = [ v 1 ]
              Callee = FunctionId 1
              Arguments = [ lit 5UL ]
              Cu = cuFrom Cu 91 }

    let program = compiled (moduleOf [ entry [ call; store64 2 0 (lit 0UL) (use' 1) ] 2 91; leaf ])
    Assert.Equal(program.FunctionCu[FunctionId 0], program.WorstCaseCu)
    Assert.Equal(uint64 (program.Text.Length / Isa.SlotBytes), program.WorstCaseCu)

// ---- Refusals ----

[<Fact>]
let ``only portable modules and known entries compile`` () =
    let good = moduleOf [ entry [] 0 Cu ]
    rejects ProfileNotPortable { good with Profile = NativeX64Ext }
    Assert.Equal(Error(UnknownEntrypoint "main"), SbpfCompiler.compile (planned good) "main" |> Result.map ignore)

    rejects (InvalidEntrypointSignature(FunctionId 0)) (moduleOf [ straight [ bv64 ] (Single bv64) [] (ret [ use' 0 ]) ])

[<Fact>]
let ``an internal pair returns in r0 and r1`` () =
    let pair =
        { straight [ bv64; rw64 ] entryReturns [] (ret [ use' 0; use' 1 ]) with
            Id = FunctionId 1
            Name = "pair" }

    let move (destination: byte) (source: byte) : Slot =
        { Opcode = Isa.ClassAlu64 ||| Isa.aluCode AluMov ||| Isa.RegisterSource
          Destination = destination
          Source = source
          Offset = 0s
          Immediate = 0 }

    let code = compiled (moduleOf [ entry [] 0 Cu; pair ]) |> decoded
    let first = code |> List.findIndex (fun slot -> slot.Opcode = Isa.Exit) |> (+) 1
    // r1 is still needed for r0 when the region takes its place.
    Assert.Equal<Slot list>([ move 0uy 1uy; move 1uy 2uy ], code |> List.skip first |> List.truncate 2)

[<Fact>]
let ``an entry that returns a pair cannot be called`` () =
    let call =
        CallDirect
            { Results = [ v 1; v 2 ]
              Callee = FunctionId 0
              Arguments = [ use' 0 ]
              Cu = cuFrom Cu 91 }

    let dead =
        { straight [ rw64 ] entryReturns [ call ] (Return([ use' 1; use' 2 ], v 91)) with
            Id = FunctionId 1
            Name = "dead" }

    rejects (PairEntrypointCalled(FunctionId 0)) (moduleOf [ entry [] 0 Cu; dead ])

[<Fact>]
let ``a block may not cost more than it was charged`` () =
    let target = moduleOf [ entry [ store64 1 0 (lit 0UL) (lit 1UL) ] 1 Cu ]

    let undercharged =
        match Planner.plan target with
        | Ok ready ->
            { ready with
                Functions =
                    ready.Functions
                    |> List.map (fun f -> { f with Blocks = f.Blocks |> List.map (fun b -> { b with CuCharge = 3UL }) }) }
        | Error error -> failwith $"{error}"

    match Validator.validate undercharged with
    | Ok validated ->
        let expected: Result<unit, SbpfError> = Error(CuChargeExceeded(FunctionId 0, bb 0, 4UL, 3UL))
        Assert.Equal(expected, SbpfCompiler.compile validated "f0" |> Result.map ignore)
    | Error error -> Assert.Fail $"{error}"

[<Fact>]
let ``spills must fit the declared frame`` () =
    let loads = List.init 12 (fun i -> i)

    let chain =
        loads
        |> List.collect (fun i ->
            let before = if i = 0 then 0 else 200 + i - 1
            [ load64 (100 + i) (200 + i) before (lit 0UL) ])

    let folds =
        loads
        |> List.map (fun i ->
            Binary(v (300 + i), Alu64, Xor, (if i = 0 then lit 0UL else use' (300 + i - 1)), use' (100 + i)))

    let body = chain @ folds @ [ store64 400 211 (lit 0UL) (use' 311) ]
    let target = { entry body 400 Cu with Claims = { claims with MaxCumulativeStack = 0u } }

    match Validator.validate (moduleOf [ target ]) with
    | Ok validated ->
        match SbpfCompiler.compile validated "f0" with
        | Error(FrameBudgetExceeded(FunctionId 0, needed, 0u)) -> Assert.True(needed > 0u)
        | other -> Assert.Fail $"{Result.map ignore other}"
    | Error error -> Assert.Fail $"{error}"
