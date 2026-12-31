/// The validator reads untrusted modules, so its time must be bounded as well as its verdicts right.
module Leana.LLIR.Tests.ScaleTests

open System.Diagnostics
open Leana.LLIR
open Leana.LLIR.Tests.Fixtures
open Xunit

[<Literal>]
let private ProgramsPerSeed = 200

[<Theory>]
[<InlineData(1)>]
[<InlineData(2)>]
[<InlineData(3)>]
[<InlineData(4)>]
let ``verdicts on generated modules match the byte-by-byte rules`` (seed: int) =
    for number in seed * ProgramsPerSeed .. (seed + 1) * ProgramsPerSeed - 1 do
        let program = GeneratedModules.generate number

        match GeneratedModules.expected program, Validator.validate (GeneratedModules.toModule program) with
        | [], Ok _ -> ()
        | allowed, Error error when List.contains error.Violation allowed -> ()
        | allowed, Ok _ -> Assert.Fail $"program {number}: expected one of {allowed}, but it was accepted"
        | allowed, Error error -> Assert.Fail $"program {number}: expected one of {allowed}, got {error}"

[<Fact>]
let ``generated modules reach every verdict`` () =
    let verdicts =
        List.init ProgramsPerSeed (GeneratedModules.generate >> GeneratedModules.expected)
        |> List.countBy List.tryHead
        |> Map.ofList

    let often verdict = Assert.True(verdicts[verdict] >= 10, $"{verdict}: {verdicts}")
    often None
    often (Some(AccessOutOfBounds 32u))
    often (Some DivisorMayBeZero)
    often (Some(UninitializedStackRead(SlotId 0)))
    often (Some(UninitializedStackRead(SlotId 1)))

/// Far above what the work takes on a busy machine, and far below what it took when the validator
/// tracked single bytes and walked the dominators for every question.
let private acceptsInTime (target: Function) =
    let limit = System.TimeSpan.FromSeconds 10.0
    let watch = Stopwatch.StartNew()
    acceptsFunction target
    Assert.True(watch.Elapsed < limit, $"validation took {watch.Elapsed}")

[<Fact>]
let ``thousands of large fills validate quickly`` () =
    let fills, bytes = 4000, 4080u
    let region index = 1000 + index
    let token index = 10_000 + index

    let fill index =
        MemSet
            { DestinationOut = v (region (index + 1))
              Destination = v (region index)
              Fill = lit 0UL
              Length = bytes
              Cu = cuFrom (token index) (token (index + 1)) }

    let instructions =
        StackAlloc(v 1, SlotId 0) :: StackAsRegion(v (region 0), v 1) :: List.init fills fill
        @ [ StackFree(v (region fills)) ]

    let entry = block 0 [ param 0 bv64; param (token 0) CuToken ] instructions (Return([ use' 0 ], v (token fills)))
    let charge = 100UL * uint64 fills

    { func 0 [ bv64 ] (Single bv64) [ { entry with CuCharge = charge } ] with
        Claims =
            { claims with
                MaxCu = charge
                SyscallMask = Syscalls.mask SolMemset } }
    |> withSlots [ slot 0 bytes 16u ]
    |> acceptsInTime

[<Fact>]
let ``deep dominator chains and long offset chains validate quickly`` () =
    let steps, loads, links = Limits.MaxBlocks - 3, 3000, Limits.MaxRangeDepth - 4
    let last, trap = steps + 1, steps + 2
    let region number = 1000 + number
    let link number = 5000 + number
    let linear = [ rw64; CuToken ]
    let enter number = List.mapi (fun index valueType -> param (10_000 + 2 * number + index) valueType) linear
    let hand number target = goto target [ use' (10_000 + 2 * number); use' (10_001 + 2 * number) ]

    // Each step learns something about the input, so every block has one more guard than the last.
    let step number =
        let below = when64 ULt (use' 0) (lit 100UL)
        block (number + 1) (enter (number + 1)) [] (BranchIf(below, hand (number + 1) (number + 2), hand (number + 1) trap))

    let chain =
        List.init links (fun index -> Binary(v (link (index + 1)), Alu32, Add, use' (link index), lit 0UL))
        @ [ Binary(v 2, Alu32, And, use' (link links), lit 56UL) ]

    let load index = load64 (20_000 + index) (region (index + 1)) (region index) (use' 2)

    let final =
        block
            last
            [ param (region 0) rw64; param 3 CuToken ]
            (chain @ List.init loads load)
            (Return([ use' 20_000; use' (region loads) ], v 3))

    let entry = block 0 ([ param 0 bv64; param (link 0) bv32 ] @ enter 0) [] (Branch(hand 0 1))
    let blocks = entry :: List.init steps step @ [ final; block trap (enter trap) [] (TrapAbort 0u) ]

    { func 0 [ bv64; bv32; rw64 ] (Pair(bv64, rw64)) (blocks |> List.map (fun item -> { item with CuCharge = 200UL })) with
        Claims =
            { claims with
                MaxCu = Limits.MaxCu
                SyscallMask = Syscalls.mask Abort } }
    |> acceptsInTime
