/// One rejecting case per linear-token, region and stack rule.
module Leana.LLIR.Tests.LinearRuleTests

open Leana.LLIR
open Leana.LLIR.Tests.Fixtures
open Xunit

// ---- Conservation ----

[<Fact>]
let ``a region that is never handed over is rejected`` () =
    straight [ rw64 ] (Single bv64) [] (ret [ lit 0UL ])
    |> rejectsFunction LinearValueDropped

[<Fact>]
let ``a region dropped on one arm only is rejected`` () =
    func
        0
        [ rw64 ]
        (Single rw64)
        [ block
              0
              [ param 0 rw64; param 1 CuToken ]
              []
              (BranchIf(when64 Eq (lit 0UL) (lit 0UL), goto 1 [ use' 0; use' 1 ], goto 2 [ use' 1 ]))
          block 1 [ param 2 rw64; param 3 CuToken ] [] (Return([ use' 2 ], v 3))
          block 2 [ param 4 CuToken ] [] (TrapAbort 0u) ]
    |> rejectsFunction LinearValueDropped

[<Fact>]
let ``a region used twice is rejected`` () =
    straight [ rw64 ] (Single rw64) [ store64 1 0 (lit 0UL) (lit 1UL) ] (ret [ use' 0 ])
    |> rejectsFunction LinearValueReused

[<Fact>]
let ``the CuToken cannot be used twice or dropped`` () =
    straight [] (Single bv64) [] (Return([ lit 0UL ], v Cu))
    |> fun target ->
        let entry = target.Blocks.Head

        { target with
            Blocks =
                [ { entry with
                      Terminator = Branch(goto 1 [ use' Cu; use' Cu ]) }
                  block 1 [ param 5 CuToken; param 6 CuToken ] [] (Return([ lit 0UL ], v 5)) ] }
    |> rejectsFunction LinearValueReused

    func
        0
        []
        (Single bv64)
        [ block 0 [ param 0 CuToken ] [] (Branch(goto 1 []))
          block 1 [] [] (TrapAbort 0u) ]
    |> rejectsFunction LinearValueDropped

[<Fact>]
let ``a linear value cannot be captured from a dominating block`` () =
    func
        0
        [ rw64 ]
        (Single rw64)
        [ block 0 [ param 0 rw64; param 1 CuToken ] [] (Branch(goto 1 [ use' 0; use' 1 ]))
          block 1 [ param 2 rw64; param 3 CuToken ] [] (Return([ use' 0 ], v 3)) ]
    |> rejectsFunction LinearValueCaptured

[<Fact>]
let ``copying a region onto itself is rejected`` () =
    let copy =
        MemCopyDisjoint
            { DestinationOut = v 1
              SourceOut = v 2
              Destination = v 0
              Source = v 0
              Length = 8u
              Cu = cuFrom Cu 91 }

    straight [ rw64 ] (Single rw64) [ copy ] (Return([ use' 1 ], v 91))
    |> rejectsFunction LinearValueReused

// ---- Regions ----

[<Fact>]
let ``a store needs write permission`` () =
    straight [ ro64 ] (Single ro64) [ store64 1 0 (lit 0UL) (lit 1UL) ] (ret [ use' 1 ])
    |> rejectsFunction (PermissionDenied ReadWrite)

    straight [ rw64 ] (Single ro64) [ RegionDowngrade(v 1, v 0); store64 2 1 (lit 0UL) (lit 1UL) ] (ret [ use' 2 ])
    |> rejectsFunction (PermissionDenied ReadWrite)

[<Fact>]
let ``an access past the end is rejected`` () =
    straight [ ro64 ] (Pair(bv64, ro64)) [ load64 1 2 0 (lit 57UL) ] (ret [ use' 1; use' 2 ])
    |> rejectsFunction (AccessOutOfBounds 64u)

    straight [ rw64 ] (Single rw64) [ store64 1 0 (lit 64UL) (lit 0UL) ] (ret [ use' 1 ])
    |> rejectsFunction (AccessOutOfBounds 64u)

[<Fact>]
let ``an unproven offset is rejected`` () =
    straight [ ro64; bv32 ] (Pair(bv64, ro64)) [ load64 2 3 0 (use' 1) ] (ret [ use' 2; use' 3 ])
    |> rejectsFunction (AccessOutOfBounds 64u)

[<Fact>]
let ``a split must stay inside the region`` () =
    straight [ rw64 ] (Pair(rw64, rw64)) [ split 1 2 0 65u ] (ret [ use' 1; use' 2 ])
    |> rejectsFunction (SplitOutOfBounds 64u)

[<Fact>]
let ``only adjacent regions join`` () =
    straight [ rw64 ] (Single rw64) [ split 1 2 0 16u; join 3 2 1 ] (ret [ use' 3 ])
    |> rejectsFunction (
        JoinNotAdjacent(v 2, v 1, Misplaced(WrongOrder, { Offset = 16L; Length = 48u }, { Offset = 0L; Length = 16u }))
    )

    straight [ rw64; rw64 ] (Single rw64) [ join 2 0 1 ] (ret [ use' 2 ])
    |> rejectsFunction (JoinNotAdjacent(v 0, v 1, Unrelated))

[<Fact>]
let ``regions of different permission do not join`` () =
    let high = regionOf 48u 8u ReadOnly

    straight [ rw64 ] (Single rw64) [ split 1 2 0 16u; RegionDowngrade(v 3, v 2); join 4 1 3 ] (ret [ use' 4 ])
    |> rejectsFunction (TypeMismatch(Region { high with Permission = ReadWrite }, Region high))

[<Fact>]
let ``a joined length must fit in 32 bits`` () =
    let huge = Region(regionOf System.UInt32.MaxValue 1u ReadOnly)

    straight [ huge; huge ] (Single huge) [ join 2 0 1 ] (ret [ use' 2 ])
    |> rejectsFunction RegionLengthOverflow

[<Fact>]
let ``only a rodata view can be released`` () =
    straight [ ro64 ] (Single bv64) [ RodataRelease(v 0) ] (ret [ lit 0UL ])
    |> rejectsFunction NotARodataView

[<Fact>]
let ``bulk lengths must fit both regions`` () =
    let fill =
        MemSet
            { DestinationOut = v 1
              Destination = v 0
              Fill = lit 0UL
              Length = 65u
              Cu = cuFrom Cu 91 }

    straight [ rw64 ] (Single rw64) [ fill ] (Return([ use' 1 ], v 91))
    |> rejectsFunction (CopyLengthOutOfBounds 64u)

// ---- Stack ----

let private open' token region slotId : Instruction list =
    [ StackAlloc(v token, SlotId slotId); StackAsRegion(v region, v token) ]

[<Fact>]
let ``a slot must be released before returning`` () =
    straight [] (Single bv64) (open' 1 2 0) (ret [ lit 0UL ])
    |> withSlots [ slot 0 8u 8u ]
    |> rejectsFunction LinearValueDropped

[<Fact>]
let ``a slot cannot be opened twice`` () =
    straight [] (Single bv64) (open' 1 2 0 @ open' 3 4 0) (ret [ lit 0UL ])
    |> withSlots [ slot 0 8u 8u ]
    |> rejectsFunction (SlotAlreadyOpen(SlotId 0))

[<Fact>]
let ``part of a slot cannot be released`` () =
    straight [] (Single bv64) (open' 1 2 0 @ [ split 3 4 2 8u; StackFree(v 3); StackFree(v 4) ]) (ret [ lit 0UL ])
    |> withSlots [ slot 0 16u 8u ]
    |> rejectsFunction (StackFreeNeedsWholeSlot(SlotId 0))

/// docs/LSBPF.md section 3: neither component of a pair may be the callee's own stack memory.
[<Fact>]
let ``a region of the function's own stack frame is never returned`` () =
    let outside = regionOf 8u 8u ReadWrite

    let own =
        Region
            { outside with
                Window = ValueSome { Slot = SlotId 0; Start = 0u } }

    let returns (returnType: ReturnType) (values: Operand list) =
        straight [ rw64 ] returnType (open' 1 2 0) (ret values) |> withSlots [ slot 0 8u 8u ]

    returns (Pair(bv64, Region outside)) [ lit 0UL; use' 2 ]
    |> rejectsFunction (TypeMismatch(Region outside, own))

    returns (Pair(Region outside, rw64)) [ use' 2; use' 0 ]
    |> rejectsFunction (TypeMismatch(Region outside, own))

    returns (Pair(bv64, own)) [ lit 0UL; use' 2 ]
    |> rejectsFunction (NotASignatureType own)

[<Fact>]
let ``an undeclared slot is rejected`` () =
    straight [] (Single bv64) (open' 1 2 3) (ret [ lit 0UL ])
    |> rejectsFunction (UnknownSlot(SlotId 3))

[<Fact>]
let ``reading unwritten stack bytes is rejected`` () =
    straight
        [ bv64 ]
        (Single bv64)
        (open' 1 2 0 @ [ store64 3 2 (lit 0UL) (use' 0); load64 4 5 3 (lit 8UL); StackFree(v 5) ])
        (ret [ use' 4 ])
    |> withSlots [ slot 0 16u 8u ]
    |> rejectsFunction (UninitializedStackRead(SlotId 0))

[<Fact>]
let ``stack bytes written on one arm only are not initialized`` () =
    let window =
        Region
            { regionOf 8u 8u ReadWrite with
                Window = ValueSome { Slot = SlotId 0; Start = 0u } }

    func
        0
        [ bv64 ]
        (Single bv64)
        [ block
              0
              [ param 0 bv64; param 1 CuToken ]
              (open' 2 3 0)
              (BranchIf(when64 Eq (use' 0) (lit 0UL), goto 1 [ use' 3; use' 1 ], goto 2 [ use' 3; use' 1 ]))
          block
              1
              [ param 4 window; param 5 CuToken ]
              [ store64 6 4 (lit 0UL) (use' 0) ]
              (Branch(goto 2 [ use' 6; use' 5 ]))
          block
              2
              [ param 7 window; param 8 CuToken ]
              [ load64 9 10 7 (lit 0UL); StackFree(v 10) ]
              (Return([ use' 9 ], v 8)) ]
    |> withSlots [ slot 0 8u 8u ]
    |> rejectsFunction (UninitializedStackRead(SlotId 0))
