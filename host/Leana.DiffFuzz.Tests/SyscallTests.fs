/// There is no x86-64 host shim for syscalls before G2. So a program with one is not portable: the
/// sBPF backend compiles it, and the x86-64 build fails and writes nothing (docs/LLIR.md section 5).
module Leana.DiffFuzz.Tests.SyscallTests

open System.IO
open System.Threading
open System.Threading.Tasks
open Leana.LLIR
open Leana.LLIR.Tests.Fixtures
open Leana.Codegen.SBPF
open Leana.Codegen.X64
open Leana.DiffFuzz
open Leana.DiffFuzz.Tests.Harness
open Leana.DiffFuzz.Tests.Programs
open Xunit

[<Literal>]
let private AccountBytes = 32

/// Holds the largest fixed-size buffer a syscall takes, the clock.
[<Literal>]
let private SlotBytes = 48u

[<Literal>]
let private SlotAlign = 16u

let private scalarCall (syscall: Syscall) (arguments: Operand list) (body: Body) : unit =
    let result = body.Fresh()

    body.Spend(fun thread ->
        SyscallStatic
            { Result = v result
              RegionsOut = []
              Syscall = syscall
              Arguments = arguments
              Cu = thread })

/// Lends the stack slot to `call` as a region. `call` returns the region's name afterwards.
let private withSlot (body: Body) (call: Operand -> ValueId -> unit) : unit =
    let address, region, after = body.Fresh(), body.Fresh(), body.Fresh()
    body.Add(StackAlloc(v address, SlotId 0))
    body.Add(StackAsRegion(v region, v address))
    call (use' region) (v after)
    body.Add(StackFree(v after))

let private intoSlot (syscall: Syscall) (body: Body) : unit =
    withSlot body (fun region after ->
        let result = body.Fresh()

        body.Spend(fun thread ->
            SyscallStatic
                { Result = v result
                  RegionsOut = [ after ]
                  Syscall = syscall
                  Arguments = [ region ]
                  Cu = thread }))

let private getReturnData (body: Body) : unit =
    withSlot body (fun programId after -> body.SyscallWithRegion(SolGetReturnData, [ programId ], [ after ]))

/// One program for every syscall the validator accepts, and so for every one x86-64 can be given.
let private programs: (Syscall * (Body -> unit)) list =
    [ SolLog, (fun body -> body.SyscallWithRegion(SolLog, [], []))
      SolLog64, scalarCall SolLog64 (List.init 5 (uint64 >> lit))
      SolLogComputeUnits, scalarCall SolLogComputeUnits []
      SolGetClockSysvar, intoSlot SolGetClockSysvar
      SolGetRentSysvar, intoSlot SolGetRentSysvar
      SolSetReturnData, (fun body -> body.SyscallWithRegion(SolSetReturnData, [], []))
      SolGetReturnData, getReturnData ]

let private programWith (syscall: Syscall) (write: Body -> unit) : Module =
    programOf $"uses_{Syscalls.name syscall}" [ entry AccountBytes [ slot 0 SlotBytes SlotAlign ] write ]

[<Fact>]
let ``every syscall the validator accepts is tried here`` () =
    let accepted = Syscalls.all |> List.filter (Syscalls.contract >> ValueOption.isSome)
    Assert.Equal<Syscall list>(accepted, List.map fst programs)

[<Fact>]
let ``a syscall compiles to sBPF, and the x86-64 build fails and writes nothing`` () : Task =
    task {
        for syscall, write in programs do
            let program = validated (programWith syscall write)
            let sbpf = SbpfCompiler.compile program EntryPoint.Symbol |> orFail
            Assert.NotEqual(0UL, sbpf.SyscallMask)

            do!
                withDirectory (fun directory ->
                    task {
                        let! built = DualTarget.build directory program CancellationToken.None
                        let refused = X64Refused(SyscallWithoutHostShim(FunctionId 0, syscall))
                        Assert.Equal(Error refused, Result.map ignore built)
                        Assert.Empty(Directory.GetFileSystemEntries directory)
                    })
    }
