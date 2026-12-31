module Leana.LLIR.Tests.AcceptTests

open Leana.LLIR
open Leana.LLIR.Tests.Fixtures
open Xunit

[<Fact>]
let ``straight-line arithmetic is accepted`` () =
    straight [ bv64; bv64 ] (Single bv64) [ Binary(v 2, Alu64, Add, use' 0, use' 1) ] (ret [ use' 2 ])
    |> acceptsFunction

[<Fact>]
let ``a region can be split, written, joined and returned`` () =
    straight
        [ rw64; bv64 ]
        (Single rw64)
        [ split 2 3 0 16u; store64 4 3 (lit 0UL) (use' 1); join 5 2 4 ]
        (ret [ use' 5 ])
    |> acceptsFunction

[<Fact>]
let ``a linear pair can be returned`` () =
    straight [ ro64 ] (Pair(bv64, ro64)) [ load64 1 2 0 (lit 56UL) ] (ret [ use' 1; use' 2 ])
    |> acceptsFunction

[<Fact>]
let ``both arms of a branch may hand over the same region`` () =
    func
        0
        [ rw64; bv64 ]
        (Single rw64)
        [ block
              0
              [ param 0 rw64; param 1 bv64; param 2 CuToken ]
              []
              (BranchIf(when64 ULt (use' 1) (lit 7UL), goto 1 [ use' 0; use' 2 ], goto 2 [ use' 0; use' 2 ]))
          block
              1
              [ param 3 rw64; param 4 CuToken ]
              [ store64 5 3 (lit 0UL) (use' 1) ]
              (Branch(goto 2 [ use' 5; use' 4 ]))
          block 2 [ param 6 rw64; param 7 CuToken ] [] (Return([ use' 6 ], v 7)) ]
    |> acceptsFunction

[<Fact>]
let ``a divisor guarded by a dominating branch is accepted`` () =
    func
        0
        [ bv64; bv64 ]
        (Single bv64)
        [ block
              0
              [ param 0 bv64; param 1 bv64; param 2 CuToken ]
              []
              (BranchIf(when64 Eq (use' 1) (lit 0UL), goto 1 [ use' 2 ], goto 2 [ use' 2 ]))
          block 1 [ param 3 CuToken ] [] (Return([ lit 0UL ], v 3))
          block 2 [ param 4 CuToken ] [ Binary(v 5, Alu64, UDivNz, use' 0, use' 1) ] (Return([ use' 5 ], v 4)) ]
    |> acceptsFunction

[<Fact>]
let ``an offset bounded by a dominating branch is accepted`` () =
    let guarded limit =
        func
            0
            [ ro64; bv32 ]
            (Pair(bv64, ro64))
            [ block
                  0
                  [ param 0 ro64; param 1 bv32; param 2 CuToken ]
                  []
                  (BranchIf(
                      { when64 ULt (use' 1) (lit limit) with
                          Width = Alu32 },
                      goto 1 [ use' 0; use' 2 ],
                      goto 2 [ use' 0; use' 2 ]
                  ))
              block
                  1
                  [ param 3 ro64; param 4 CuToken ]
                  [ load64 5 6 3 (use' 1) ]
                  (Return([ use' 5; use' 6 ], v 4))
              block 2 [ param 7 ro64; param 8 CuToken ] [] (Return([ lit 0UL; use' 7 ], v 8)) ]

    acceptsFunction (guarded 57UL)
    // One more value would let the last load end at byte 65 of 64.
    rejectsFunction (AccessOutOfBounds 64u) (guarded 58UL)

[<Theory>]
[<InlineData(1u, 0UL, 1UL, 1UL)>]
[<InlineData(10u, 0UL, 1UL, 10UL)>]
[<InlineData(4u, 0UL, 3UL, 10UL)>]
[<InlineData(1u, 9UL, 1UL, 3UL)>]
let ``a counted loop with an exact trip count is accepted`` (trips: uint32, start: uint64, step: uint64, limit: uint64) =
    acceptsFunction (countedLoop trips start step limit)

[<Fact>]
let ``a stack slot can be written, read and released`` () =
    straight
        [ bv64 ]
        (Single bv64)
        [ StackAlloc(v 1, SlotId 0)
          StackAsRegion(v 2, v 1)
          store64 3 2 (lit 8UL) (use' 0)
          load64 4 5 3 (lit 8UL)
          StackFree(v 5) ]
        (ret [ use' 4 ])
    |> withSlots [ slot 0 16u 8u ]
    |> acceptsFunction

[<Fact>]
let ``a rodata view can be read and released`` () =
    let view =
        RegionFromRodata
            { Region = v 0
              Symbol = RodataId 0
              Start = 0u
              Length = 8u }

    let target =
        straight [] (Single bv64) [ view; load64 1 2 0 (lit 0UL); RodataRelease(v 2) ] (ret [ use' 1 ])

    let symbol =
        { Id = RodataId 0
          Name = "k"
          Offset = 8u
          Align = 8u
          Bytes = List.replicate 8 1uy }

    accepts
        { moduleOf [ target ] with
            Rodata = [ symbol ] }

[<Fact>]
let ``a trap discharges live linear values`` () =
    straight [ rw64 ] (Single bv64) [] (TrapAbort 1u)
    |> fun target ->
        { target with
            Claims =
                { claims with
                    SyscallMask = Syscalls.mask Abort } }
    |> acceptsFunction

[<Fact>]
let ``a native module may call a whitelisted C symbol`` () =
    let call =
        ExternCCall
            { Result = v 1
              Symbol = "getpid"
              Arguments = []
              Cu = cuFrom Cu 91 }

    let native allowed =
        { moduleOf [ straight [ bv64 ] (Single bv64) [ call ] (Return([ use' 1 ], v 91)) ] with
            Profile = NativeX64Ext
            ExternSymbols = allowed }

    accepts (native [ "getpid" ])
    rejects (ExternSymbolNotAllowed "getpid") (native [])

    let clash = native [ "getpid" ]
    let renamed = clash.Functions |> List.map (fun target -> { target with Name = "getpid" })
    rejects (ExternSymbolNotAllowed "getpid") { clash with Functions = renamed }
    rejects (ExternCallInPortableModule "getpid") { native [ "getpid" ] with Profile = PortableDual }

[<Fact>]
let ``a planned module validates`` () =
    let unplanned =
        { countedLoop 10u 0UL 1UL 10UL with
            Claims = Planner.unplanned
            Frame = Planner.frameOf [] }

    match Planner.plan (moduleOf [ unplanned ]) with
    | Ok planned -> accepts planned
    | Error error -> Assert.Fail $"{error}"
