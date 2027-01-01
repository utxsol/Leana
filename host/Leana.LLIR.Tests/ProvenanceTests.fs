/// Where regions lie after calls, branches and loops, and that nothing else is ever believed.
module Leana.LLIR.Tests.ProvenanceTests

open Leana.LLIR
open Leana.LLIR.Tests.Fixtures
open Xunit

let private rw length : ValueType = Region(regionOf length 8u ReadWrite)
let private ro length : ValueType = Region(regionOf length 8u ReadOnly)

/// What planning and then validating a module finds. The planner fills in frames and claims.
let private planned (llir: Module) : Violation list =
    match Planner.plan llir |> Result.bind Validator.validate with
    | Ok _ -> []
    | Error error -> [ error.Violation ]

let private accepts (llir: Module) : unit = Assert.Equal<Violation list>([], planned llir)

/// The 64-byte region of every caller here is split into these.
let private low, high = rw 16u, rw 48u

let private numbered id (target: Function) : Function =
    { target with
        Id = FunctionId id
        Name = $"f{id}" }

let private call callee results arguments (taken, returned) : Instruction =
    CallDirect
        { Results = results |> List.map v
          Callee = FunctionId callee
          Arguments = arguments |> List.map use'
          Cu = cuFrom taken returned }

/// A caller that splits its region into values 1 and 2 and then runs `body`, which ends with the
/// CuToken in `cu` and the region in `result`.
let private caller (body: Instruction list) (result: int) (cu: int) : Function =
    straight [ rw64 ] (Single rw64) (split 1 2 0 16u :: body) (Return([ use' result ], v cu))

// ---- Helpers, each a function 1 over one region ----

let private identity valueType = straight [ valueType ] (Single valueType) [] (ret [ use' 0 ]) |> numbered 1

let private writes valueType =
    straight [ valueType ] (Single valueType) [ store64 1 0 (lit 8UL) (lit 7UL) ] (ret [ use' 1 ])
    |> numbered 1

let private splitsAndJoins valueType =
    straight [ valueType ] (Single valueType) [ split 1 2 0 8u; join 3 1 2 ] (ret [ use' 3 ])
    |> numbered 1

/// Writes on one path only, and returns from a block both paths reach.
let private converges valueType =
    func
        1
        [ valueType ]
        (Single valueType)
        [ block 0 [ param 0 valueType; param 1 CuToken ] [ load64 2 3 0 (lit 0UL) ]
          <| BranchIf(when64 Eq (use' 2) (lit 0UL), goto 1 [ use' 3; use' 1 ], goto 2 [ use' 3; use' 1 ])
          block 1 [ param 4 valueType; param 5 CuToken ] [ store64 6 4 (lit 0UL) (lit 1UL) ]
          <| Branch(goto 2 [ use' 6; use' 5 ])
          block 2 [ param 7 valueType; param 8 CuToken ] [] (Return([ use' 7 ], v 8)) ]

/// Returns from each path on its own.
let private returnsTwice valueType =
    func
        1
        [ valueType ]
        (Single valueType)
        [ block 0 [ param 0 valueType; param 1 CuToken ] [ load64 2 3 0 (lit 0UL) ]
          <| BranchIf(when64 Eq (use' 2) (lit 0UL), goto 1 [ use' 3; use' 1 ], goto 2 [ use' 3; use' 1 ])
          block 1 [ param 4 valueType; param 5 CuToken ] [ store64 6 4 (lit 0UL) (lit 1UL) ] (Return([ use' 6 ], v 5))
          block 2 [ param 7 valueType; param 8 CuToken ] [] (Return([ use' 7 ], v 8)) ]

/// Three passes, each handing the region to the next.
let private loops valueType =
    let latch =
        BranchLoopBack
            { MaxTrips = 3u
              Condition = when64 ULt (use' 5) (lit 3UL)
              Header = goto 1 [ use' 5; use' 6; use' 11 ]
              Exit = goto 2 [ use' 6; use' 11 ] }

    func
        1
        [ valueType ]
        (Single valueType)
        [ block 0 [ param 0 valueType; param 1 CuToken ] [] (Branch(goto 1 [ lit 0UL; use' 0; use' 1 ]))
          block 1 [ param 2 bv64; param 3 valueType; param 4 CuToken ] [] (Branch(goto 3 [ use' 3; use' 4 ]))
          block
              3
              [ param 10 valueType; param 11 CuToken ]
              [ Binary(v 5, Alu64, Add, use' 2, lit 1UL); store64 6 10 (lit 0UL) (use' 2) ]
              latch
          block 2 [ param 7 valueType; param 8 CuToken ] [] (Return([ use' 7 ], v 8)) ]

/// Function 1 calls function 2, which writes.
let private nested valueType : Function list =
    [ straight [ valueType ] (Single valueType) [ call 2 [ 1 ] [ 0 ] (Cu, 91) ] (Return([ use' 1 ], v 91))
      |> numbered 1
      writes valueType |> numbered 2 ]

let private helpers: (string * (ValueType -> Function list)) list =
    [ "identity", identity >> List.singleton
      "writes", writes >> List.singleton
      "splits and joins", splitsAndJoins >> List.singleton
      "converges", converges >> List.singleton
      "returns twice", returnsTwice >> List.singleton
      "loops", loops >> List.singleton
      "nested", nested ]

let helperNames: objnull array list = helpers |> List.map (fun (name, _) -> [| box name |])

let private helper (name: string) : ValueType -> Function list =
    helpers |> List.find (fun (known, _) -> known = name) |> snd

// ---- Accepted: the result certainly lies where the argument did ----

[<Theory; MemberData(nameof helperNames)>]
let ``the low half rejoins after a call`` (name: string) =
    moduleOf (caller [ call 1 [ 3 ] [ 1 ] (Cu, 91); join 4 3 2 ] 4 91 :: helper name low) |> accepts

[<Theory; MemberData(nameof helperNames)>]
let ``the high half rejoins after a call`` (name: string) =
    moduleOf (caller [ call 1 [ 3 ] [ 2 ] (Cu, 91); join 4 1 3 ] 4 91 :: helper name high) |> accepts

[<Theory; MemberData(nameof helperNames)>]
let ``both halves rejoin after separate calls, twice over`` (name: string) =
    let halves = rw 32u

    let body =
        [ split 1 2 0 32u
          call 1 [ 3 ] [ 1 ] (Cu, 91)
          call 1 [ 4 ] [ 2 ] (91, 92)
          call 1 [ 5 ] [ 3 ] (92, 93)
          join 6 5 4 ]

    straight [ rw64 ] (Single rw64) body (Return([ use' 6 ], v 93)) :: helper name halves
    |> moduleOf
    |> accepts

[<Fact>]
let ``a callee may come before or after its caller`` () =
    let main = caller [ call 1 [ 3 ] [ 1 ] (Cu, 91); join 4 3 2 ] 4 91
    moduleOf (nested low @ [ main ]) |> accepts
    moduleOf (main :: List.rev (nested low)) |> accepts

/// Takes a region and returns both of its halves.
let private halving =
    straight [ low ] (Pair(rw 8u, rw 8u)) [ split 1 2 0 8u ] (ret [ use' 1; use' 2 ])
    |> numbered 1

[<Fact>]
let ``results that point into the middle of an argument rejoin in order`` () =
    let body = [ call 1 [ 3; 4 ] [ 1 ] (Cu, 91); join 5 4 2; join 6 3 5 ]
    moduleOf [ caller body 6 91; halving ] |> accepts

[<Fact>]
let ``a helper that downgrades leaves the place alone`` () =
    let downgrades = straight [ low ] (Single(ro 16u)) [ RegionDowngrade(v 1, v 0) ] (ret [ use' 1 ]) |> numbered 1
    let body = [ call 1 [ 3 ] [ 1 ] (Cu, 91); RegionDowngrade(v 4, v 2); join 5 3 4 ]
    let main = straight [ rw64 ] (Single ro64) (split 1 2 0 16u :: body) (Return([ use' 5 ], v 91))
    moduleOf [ main; downgrades ] |> accepts

/// Splits into 1 and 2, forks, and joins what blocks 1 and 2 hand to block 3 as 20 and 21.
let private fork first firstCu second secondCu : Function =
    func
        0
        [ rw64 ]
        (Single rw64)
        [ block 0 [ param 0 rw64; param 9 CuToken ] [ split 1 2 0 32u ]
          <| BranchIf(when64 Eq (lit 0UL) (lit 1UL), goto 1 [ use' 1; use' 2; use' 9 ], goto 2 [ use' 1; use' 2; use' 9 ])
          block 1 [ param 3 (rw 32u); param 4 (rw 32u); param 5 CuToken ] (fst first)
          <| Branch(goto 3 (snd first @ [ use' firstCu ]))
          block 2 [ param 6 (rw 32u); param 7 (rw 32u); param 8 CuToken ] (fst second)
          <| Branch(goto 3 (snd second @ [ use' secondCu ]))
          block 3 [ param 20 (rw 32u); param 21 (rw 32u); param 22 CuToken ] [ join 23 20 21 ] (Return([ use' 23 ], v 22)) ]

[<Fact>]
let ``paths that agree after a call on one of them rejoin`` () =
    let called = [ call 1 [ 10 ] [ 3 ] (5, 11) ], [ use' 10; use' 4 ]
    moduleOf [ fork called 11 ([], [ use' 6; use' 7 ]) 8; writes (rw 32u) ] |> accepts

// ---- Refused: the paths, or the calls, do not establish it ----

/// Why the join of a module is refused, whichever two values it names.
let private causeOf (llir: Module) : JoinCause =
    match planned llir with
    | [ JoinNotAdjacent(_, _, cause) ] -> cause
    | other -> failwith $"expected a refused join, got {other}"

let private refused (cause: JoinCause) (llir: Module) : unit = Assert.Equal(cause, causeOf llir)

let private refusedJoin (cause: JoinCause) (functions: Function list) : unit = moduleOf functions |> refused cause

/// Bytes `first` and `second` of one older region, as `offset, length`.
let private misplaced kind (offset, length) (next, rest) : JoinCause =
    Misplaced(kind, { Offset = offset; Length = length }, { Offset = next; Length = rest })

[<Fact>]
let ``paths that swap the halves do not rejoin`` () =
    let swapsSecond = fork ([], [ use' 3; use' 4 ]) 5 ([], [ use' 7; use' 6 ]) 8
    let swapsFirst = fork ([], [ use' 4; use' 3 ]) 5 ([], [ use' 6; use' 7 ]) 8
    refusedJoin (PlaceLost(LowPart, AtMerge(bb 3))) [ swapsSecond ]
    refusedJoin (PlaceLost(LowPart, AtMerge(bb 3))) [ swapsFirst ]
    let swapsBoth = fork ([], [ use' 4; use' 3 ]) 5 ([], [ use' 7; use' 6 ]) 8
    refusedJoin (misplaced WrongOrder (32L, 32u) (0L, 32u)) [ swapsBoth ]

[<Fact>]
let ``regions from two parameters do not join, even through calls`` () =
    let body = [ call 1 [ 2 ] [ 0 ] (Cu, 91); call 1 [ 3 ] [ 1 ] (91, 92); join 4 2 3 ]
    let main = straight [ low; low ] (Single(rw 32u)) body (Return([ use' 4 ], v 92))
    refusedJoin Unrelated [ main; identity low ]

/// The reproducer for the one relationship no summary can give: the caller knows that the
/// arguments are neighbours, but nothing in the callee's signature says so.
let private joinsItsParameters: Function =
    straight [ low; high ] (Single rw64) [ join 2 0 1 ] (ret [ use' 2 ]) |> numbered 1

[<Fact>]
let ``a callee cannot join two parameters, whatever its only caller passes`` () =
    let internal' = { joinsItsParameters with Visibility = Internal }
    refusedJoin Unrelated [ caller [ call 1 [ 3 ] [ 1; 2 ] (Cu, 91) ] 3 91; internal' ]
    moduleOf [ joinsItsParameters ] |> rejects (JoinNotAdjacent(v 0, v 1, Unrelated))

[<Fact>]
let ``the wrong order, a gap and an overlap do not join after a call`` () =
    let halves = call 1 [ 3; 4 ] [ 1 ] (Cu, 91)
    // Bytes 0 to 8, 8 to 16 and 16 to 64 are values 3, 4 and 2.
    let wrong cause joins result = refusedJoin cause [ caller (halves :: joins) result 91; halving ]
    wrong (misplaced WrongOrder (8L, 8u) (0L, 8u)) [ join 5 4 3 ] 5
    wrong (misplaced Gap (0L, 8u) (16L, 48u)) [ join 5 3 2 ] 5
    wrong (misplaced WrongOrder (16L, 48u) (0L, 16u)) [ join 5 3 4; join 6 2 5 ] 6
    wrong (misplaced WrongOrder (8L, 56u) (0L, 8u)) [ join 5 4 2; join 6 5 3 ] 6

[<Fact>]
let ``a helper cannot keep part of its input`` () =
    straight [ low ] (Single(rw 8u)) [ split 1 2 0 8u ] (ret [ use' 1 ])
    |> rejectsFunction LinearValueDropped

    // The caller gets both parts, but joins only one.
    let body = [ call 1 [ 3; 4 ] [ 1 ] (Cu, 91); join 5 4 2 ]
    let main = straight [ rw64 ] (Single(rw 56u)) (split 1 2 0 16u :: body) (Return([ use' 5 ], v 91))
    moduleOf [ main; halving ] |> rejects LinearValueDropped

/// Returns its two parameters, on either of two paths, in order or swapped.
let private maySwap (firstSwaps: bool) (secondSwaps: bool) : Function =
    let ordered swaps low high = if swaps then [ use' high; use' low ] else [ use' low; use' high ]

    func
        1
        [ low; low; bv64 ]
        (Pair(low, low))
        [ block 0 [ param 0 low; param 1 low; param 2 bv64; param 9 CuToken ] []
          <| BranchIf(when64 Eq (use' 2) (lit 0UL), goto 1 [ use' 0; use' 1; use' 9 ], goto 2 [ use' 0; use' 1; use' 9 ])
          block 1 [ param 3 low; param 4 low; param 5 CuToken ] [] (Return(ordered firstSwaps 3 4, v 5))
          block 2 [ param 6 low; param 7 low; param 8 CuToken ] [] (Return(ordered secondSwaps 6 7, v 8)) ]

[<Fact>]
let ``a helper whose paths return different regions says nothing`` () =
    let main =
        let callee =
            CallDirect
                { Results = [ v 3; v 4 ]
                  Callee = FunctionId 1
                  Arguments = [ use' 1; use' 2; lit 0UL ]
                  Cu = cuFrom Cu 91 }

        straight [ rw 32u ] (Single(rw 32u)) [ split 1 2 0 16u; callee; join 5 3 4 ] (Return([ use' 5 ], v 91))

    moduleOf [ main; maySwap false false ] |> accepts
    refusedJoin (PlaceLost(LowPart, AtCall(FunctionId 1))) [ main; maySwap false true ]
    refusedJoin (PlaceLost(LowPart, AtCall(FunctionId 1))) [ main; maySwap true false ]
    refusedJoin (misplaced WrongOrder (16L, 16u) (0L, 16u)) [ main; maySwap true true ]

[<Fact>]
let ``permissions must still match after a call`` () =
    let downgrades = straight [ low ] (Single(ro 16u)) [ RegionDowngrade(v 1, v 0) ] (ret [ use' 1 ]) |> numbered 1

    moduleOf [ caller [ call 1 [ 3 ] [ 1 ] (Cu, 91); join 4 3 2 ] 4 91; downgrades ]
    |> rejects (TypeMismatch(ro 48u, high))

[<Fact>]
let ``a call still uses up its argument`` () =
    let twice = [ call 1 [ 3 ] [ 1 ] (Cu, 91); call 1 [ 4 ] [ 1 ] (91, 92); join 5 3 2 ]
    moduleOf [ caller twice 5 92; identity low ] |> rejects LinearValueReused
    let original = [ call 1 [ 3 ] [ 1 ] (Cu, 91); join 4 1 2 ]
    moduleOf [ caller original 4 91; identity low ] |> rejects LinearValueReused
    let main = straight [ rw64 ] (Single low) [ split 1 2 0 16u; call 1 [ 3 ] [ 1 ] (Cu, 91) ] (Return([ use' 3 ], v 91))
    moduleOf [ main; identity low ] |> rejects LinearValueDropped

/// Returns its two parameters in the other order.
let private trades = straight [ low; low ] (Pair(low, low)) [] (ret [ use' 1; use' 0 ]) |> numbered 1

[<Fact>]
let ``a helper that trades its arguments trades their places too`` () =
    // 1 and 2 are the low and high halves, so result 3 is the high one and 4 the low one.
    let main whole =
        let body = [ split 1 2 0 16u; call 1 [ 3; 4 ] [ 1; 2 ] (Cu, 91); whole ]
        straight [ rw 32u ] (Single(rw 32u)) body (Return([ use' 5 ], v 91))

    moduleOf [ main (join 5 4 3); trades ] |> accepts
    refusedJoin (misplaced WrongOrder (16L, 16u) (0L, 16u)) [ main (join 5 3 4); trades ]

[<Fact>]
let ``places are added up through two levels of calls`` () =
    let passesOn =
        straight [ low ] (Pair(rw 8u, rw 8u)) [ call 2 [ 1; 2 ] [ 0 ] (Cu, 91) ] (Return([ use' 1; use' 2 ], v 91))
        |> numbered 1

    let inner = halving |> numbered 2
    let halves = call 1 [ 3; 4 ] [ 1 ] (Cu, 91)
    moduleOf [ caller [ halves; join 5 4 2; join 6 3 5 ] 6 91; passesOn; inner ] |> accepts
    // Bytes 0 to 8 and 16 to 64 have a gap between them.
    refusedJoin (misplaced Gap (0L, 8u) (16L, 48u)) [ caller [ halves; join 5 3 2; join 6 5 4 ] 6 91; passesOn; inner ]

// ---- Regions that have nothing to do with each other ----

let private view region start : Instruction =
    RegionFromRodata
        { Region = v region
          Symbol = RodataId 0
          Start = start
          Length = 16u }

let private withTable (functions: Function list) : Module =
    let table =
        { Id = RodataId 0
          Name = "table"
          Offset = 8u
          Align = 8u
          Bytes = List.replicate 32 0uy }

    { moduleOf functions with
        Rodata = [ table ] }

[<Fact>]
let ``views of the same constant do not join, even where their bytes overlap`` () =
    let joined start =
        let body = [ view 1 0u; view 2 start; join 3 1 2 ]
        straight [] (Single(Region(regionOf 32u 8u ReadOnly))) body (ret [ use' 3 ])

    for start in [ 0u; 8u; 16u ] do
        withTable [ joined start ] |> refused Unrelated

[<Fact>]
let ``a region a callee brings along is no part of its argument`` () =
    let sealedLow = ro 16u
    let brings = straight [ sealedLow ] (Pair(sealedLow, sealedLow)) [ view 1 0u ] (ret [ use' 0; use' 1 ]) |> numbered 1

    let main (whole: int) (other: int) =
        let body =
            [ split 1 2 0 16u
              RegionDowngrade(v 3, v 1)
              RegionDowngrade(v 4, v 2)
              call 1 [ 5; 6 ] [ 3 ] (Cu, 91)
              join 7 whole 4 ]

        straight [ rw 32u ] (Pair(ro 32u, sealedLow)) body (Return([ use' 7; use' other ], v 91))

    withTable [ main 5 6; brings ] |> accepts
    withTable [ main 6 5; brings ] |> refused Unrelated

    // The same when it comes through two calls.
    let relays =
        straight
            [ sealedLow ]
            (Pair(sealedLow, sealedLow))
            [ call 2 [ 1; 2 ] [ 0 ] (Cu, 91) ]
            (Return([ use' 1; use' 2 ], v 91))
        |> numbered 1

    let behind =
        straight [ sealedLow ] (Pair(sealedLow, sealedLow)) [ view 1 0u ] (ret [ use' 0; use' 1 ]) |> numbered 2

    withTable [ main 5 6; relays; behind ] |> accepts
    withTable [ main 6 5; relays; behind ] |> refused Unrelated

[<Fact>]
let ``a stack region still cannot be passed to a function`` () =
    let body =
        [ StackAlloc(v 1, SlotId 0)
          StackAsRegion(v 2, v 1)
          split 3 4 2 16u
          call 1 [ 5 ] [ 3 ] (Cu, 91) ]

    let main = straight [] (Single bv64) body (Return([ lit 0UL ], v 91)) |> withSlots [ slot 0 32u 8u ]

    let carved =
        Region
            { regionOf 16u 8u ReadWrite with
                Window = ValueSome { Slot = SlotId 0; Start = 0u } }

    moduleOf [ main; identity low ] |> rejects (TypeMismatch(low, carved))

// ---- Loops ----

/// Halves 1 and 2 of 32 bytes enter a loop's latch as 10 and 11, and go back as `back`. They leave
/// it as `out`, and are joined after it.
let private loopWithExit (bodyCode: Instruction list) (back: Operand list) (out: Operand list) cu : Function =
    let latch =
        BranchLoopBack
            { MaxTrips = 3u
              Condition = when64 ULt (use' 13) (lit 3UL)
              Header = goto 1 (use' 13 :: back @ [ use' cu ])
              Exit = goto 2 (out @ [ use' cu ]) }

    func
        0
        [ rw 32u ]
        (Single(rw 32u))
        [ block 0 [ param 0 (rw 32u); param 9 CuToken ] [ split 1 2 0 16u ] (Branch(goto 1 [ lit 0UL; use' 1; use' 2; use' 9 ]))
          block 1 [ param 8 bv64; param 30 low; param 31 low; param 32 CuToken ] []
          <| Branch(goto 3 [ use' 30; use' 31; use' 32 ])
          block 3 [ param 10 low; param 11 low; param 12 CuToken ]
          <| Binary(v 13, Alu64, Add, use' 8, lit 1UL) :: bodyCode
          <| latch
          block 2 [ param 20 low; param 21 low; param 22 CuToken ] [ join 23 20 21 ] (Return([ use' 23 ], v 22)) ]

let private loopWith bodyCode back cu : Function = loopWithExit bodyCode back back cu

[<Fact>]
let ``halves a loop preserves rejoin after it`` () =
    accepts (moduleOf [ loopWith [] [ use' 10; use' 11 ] 12 ])
    let body = [ call 1 [ 14 ] [ 10 ] (12, 15); store64 16 11 (lit 0UL) (use' 8) ]
    accepts (moduleOf [ loopWith body [ use' 14; use' 16 ] 15; writes low ])
    // Joined and split again in every pass.
    accepts (moduleOf [ loopWith [ join 14 10 11; split 15 16 14 16u ] [ use' 15; use' 16 ] 12 ])

[<Fact>]
let ``what holds on the first pass only is not believed`` () =
    let rejoined = [ join 14 10 11; split 15 16 14 16u ]
    let kept, swapped = [ use' 15; use' 16 ], [ use' 16; use' 15 ]
    accepts (moduleOf [ loopWithExit rejoined kept kept 12 ])
    // Joined in order on the first pass and in the wrong order on the second.
    refusedJoin (PlaceLost(LowPart, AtLoop(bb 1))) [ loopWithExit rejoined swapped kept 12 ]
    // The first exit has them in order, and the second swapped.
    refusedJoin (PlaceLost(LowPart, AtLoop(bb 1))) [ loopWithExit [] [ use' 11; use' 10 ] [ use' 10; use' 11 ] 12 ]

[<Fact>]
let ``halves a loop swaps do not rejoin, after it or inside it`` () =
    // Reported from the first pass, whose exit edge already has them swapped.
    let swapped = misplaced WrongOrder (16L, 16u) (0L, 16u)
    refusedJoin swapped [ loopWith [] [ use' 11; use' 10 ] 12 ]
    refusedJoin swapped [ loopWith [ join 14 10 11; split 15 16 14 16u ] [ use' 16; use' 15 ] 12 ]
    let throughCall = [ call 1 [ 14 ] [ 10 ] (12, 15) ]
    refusedJoin swapped [ loopWith throughCall [ use' 11; use' 14 ] 15; identity low ]

/// The pieces of a correction chain of `loops` loops: its stages have `loops + 2` empty regions, the
/// whole input, and the CuToken. A loop's header has the values of its stage, and its latch those of
/// a later one.
type private Chain(loops: int) =
    let count = loops + 2
    let whole, cu, next = count + 1, count + 2, count + 3
    let number stage index = 1000 * (stage + 1) + index
    let latch stage = stage + loops + 1
    let regions stage = [ 1..count ] @ [ whole ] |> List.map (number stage >> use')

    let parameters stage =
        ([ 1..count ] |> List.map (fun index -> param (number stage index) (rw 0u)))
        @ [ param (number stage whole) rw64; param (number stage cu) CuToken ]

    let enter stage arguments =
        goto (2 * stage + 1) (if stage < loops then lit 0UL :: arguments else arguments)

    /// Loop `stage` hands itself its regions with `stage` and the next one swapped.
    let back stage : Edge =
        let place index = if index = stage then stage + 1 elif index = stage + 1 then stage else index
        let swapped = regions (latch stage) |> List.permute place
        goto (2 * stage + 1) (use' (number stage next) :: swapped @ [ use' (number (latch stage) cu) ])

    let repeat stage : Terminator =
        BranchLoopBack
            { MaxTrips = 3u
              Condition = when64 ULt (use' (number stage next)) (lit 3UL)
              Header = back stage
              Exit = enter (stage + 1) (regions (latch stage) @ [ use' (number (latch stage) cu) ]) }

    let loop stage : Block list =
        let header = param (number stage 0) bv64 :: parameters stage
        let count' = Binary(v (number stage next), Alu64, Add, use' (number stage 0), lit 1UL)

        [ block (2 * stage + 1) header [] (Branch(goto (2 * stage + 2) (regions stage @ [ use' (number stage cu) ])))
          block (2 * stage + 2) (parameters (latch stage)) [ count' ] (repeat stage) ]

    /// Value 1 is the empty region at the end, and 2, 3, ... are those at the start.
    let entry: Block =
        let splits =
            split 502 1 0 64u
            :: ([ 2..count ] |> List.map (fun index -> split index (501 + index) (500 + index) 0u))

        let entering = ([ 1..count ] |> List.map use') @ [ use' (501 + count); use' 999 ]
        block 0 [ param 0 rw64; param 999 CuToken ] splits (Branch(enter 0 entering))

    member _.Function(ending: (int -> int) -> int -> Block) : Function =
        let last = { ending (number loops) (2 * loops + 1) with Parameters = parameters loops }
        func 0 [ rw64 ] (Single rw64) (entry :: List.collect loop [ 0 .. loops - 1 ] @ [ last ])

/// Loops in a row, over empty regions that all start where the input does except the first, which
/// starts at its end. Loop i swaps regions i and i+1. So the first loop visibly changes region 1,
/// and each loop after it does so only once the change before it is known. The last region is never
/// swapped. The final block gets the regions, then the whole input, and runs `ending`.
let private correctionChain (loops: int) (ending: (int -> int) -> int -> Block) : Function =
    Chain(loops).Function ending

/// Ends by joining the empty region at `index` in front of the whole input.
let private joiningAtTheEnd loops index : Module =
    let ending number id =
        block id [] [ join 998 (number index) (number (loops + 3)) ] (TrapAbort 0u)

    moduleOf [ correctionChain loops ending ]

[<Fact>]
let ``loops whose changes uncover each other are settled soundly and in bounded time`` () =
    // Swapped regions never keep their origin, however late that comes out.
    for loops in [ 1; 2; 3; 8 ] do
        for index in [ 1 .. loops + 1 ] do
            match causeOf (joiningAtTheEnd loops index) with
            // Wrong already on the way in, or changed by a loop.
            | Misplaced(WrongOrder, _, _)
            | PlaceLost(_, AtLoop _) -> ()
            | other -> Assert.Fail $"{loops} loops, region {index}: {other}"

    // The untouched one keeps it, until there are more corrections than the validator makes.
    accepts (joiningAtTheEnd 1 3)

    match causeOf (joiningAtTheEnd 2 4) with
    | PlaceLost(_, AtLoop _) -> ()
    | other -> Assert.Fail $"{other}"
    let harmless = moduleOf [ correctionChain 40 (fun _ id -> block id [] [] (TrapAbort 0u)) ]
    accepts harmless

/// The second loop's change shows only once the first one's correction is made, so the function has
/// to be typed a third time before anything is returned.
[<Fact>]
let ``a correction that uncovers another is not taken on trust`` () =
    match causeOf (joiningAtTheEnd 2 3) with
    | PlaceLost(_, AtLoop _) -> ()
    | other -> Assert.Fail $"{other}"

/// Each path cuts a different one of two regions in half, and hands the other one on whole. The two
/// halves are neighbours on both paths, but they come from a different region on each, so neither
/// keeps a place where the paths meet. Refusing this is an intentional limitation of G1: a block
/// parameter keeps a place only if every edge gives it the same one, and nothing records that two
/// parameters stay neighbours while their places differ. docs/LLIR.md states this limit under
/// `reg_join`.
[<Fact>]
let ``halves of different regions are refused where paths meet`` () =
    let part, both = rw 16u, rw 32u
    let regions = [ use' 0; use' 1; use' 9 ]
    let fork = BranchIf(when64 Eq (use' 2) (lit 0UL), goto 1 regions, goto 2 regions)
    let held first = [ param first both; param (first + 1) both; param (first + 2) CuToken ]
    let onward halves other cu = Branch(goto 3 [ use' halves; use' (halves + 1); use' other; use' cu ])
    let met = [ param 20 part; param 21 part; param 22 both; param 23 CuToken ]

    let chooses =
        func
            0
            [ both; both; bv64 ]
            (Pair(both, both))
            [ block 0 [ param 0 both; param 1 both; param 2 bv64; param 9 CuToken ] [] fork
              block 1 (held 10) [ split 13 14 10 16u ] (onward 13 11 12)
              block 2 (held 15) [ split 18 19 16 16u ] (onward 18 15 17)
              block 3 met [ join 24 20 21 ] (Return([ use' 24; use' 22 ], v 23)) ]

    moduleOf [ chooses ]
    |> rejects (JoinNotAdjacent(v 20, v 21, PlaceLost(LowPart, AtMerge(bb 3))))

// ---- Hostile modules ----

[<Fact>]
let ``recursion is refused before any summary is used`` () =
    let recursive = straight [ low ] (Single low) [ call 1 [ 1 ] [ 0 ] (Cu, 91) ] (Return([ use' 1 ], v 91)) |> numbered 1
    let main = caller [ call 1 [ 3 ] [ 1 ] (Cu, 91); join 4 3 2 ] 4 91
    moduleOf [ main; recursive ] |> rejects RecursiveCall

    let first = straight [ low ] (Single low) [ call 2 [ 1 ] [ 0 ] (Cu, 91) ] (Return([ use' 1 ], v 91)) |> numbered 1
    let second = straight [ low ] (Single low) [ call 1 [ 1 ] [ 0 ] (Cu, 91) ] (Return([ use' 1 ], v 91)) |> numbered 2
    moduleOf [ main; first; second ] |> rejects RecursiveCall

[<Fact>]
let ``a callee is checked before its caller uses it`` () =
    let main = caller [ call 1 [ 3 ] [ 1 ] (Cu, 91); join 4 3 2 ] 4 91
    let drops = straight [ low; low ] (Single low) [] (ret [ use' 0 ]) |> numbered 1
    moduleOf [ main; drops ] |> rejects LinearValueDropped
    moduleOf [ main; identity high ] |> rejects (TypeMismatch(high, low))
    moduleOf [ main; maySwap false false ] |> rejects (ArgumentCount(3, 1))
    moduleOf [ main ] |> rejects (UnknownFunction(FunctionId 1))

[<Fact>]
let ``a callee that never returns says nothing about its result`` () =
    let diverges = straight [ low ] (Single low) [] (TrapAbort 0u) |> numbered 1
    let body = [ call 1 [ 3 ] [ 1 ] (Cu, 91); join 4 3 2 ]
    refusedJoin (PlaceLost(LowPart, AtCall(FunctionId 1))) [ caller body 4 91; diverges ]

[<Fact>]
let ``edges that pass too little are refused, forward or backward`` () =
    moduleOf [ fork ([], [ use' 3; use' 4 ]) 5 ([], [ use' 6 ]) 8 ] |> rejects (EdgeArgumentCount(3, 2))
    moduleOf [ loopWith [] [ use' 10 ] 12 ] |> rejects (EdgeArgumentCount(4, 3))

// ---- What backends see ----

[<Fact>]
let ``call results and block parameters keep a pointer of their own`` () =
    let main = caller [ call 1 [ 3 ] [ 2 ] (Cu, 91); join 4 1 3 ] 4 91
    let llir = Planner.plan (moduleOf [ main; converges high ]) |> Result.bind Validator.validate

    match llir with
    | Error error -> Assert.Fail $"{error}"
    | Ok validated ->
        let caller, callee = validated.Facts(FunctionId 0), validated.Facts(FunctionId 1)
        Assert.Equal(Based(v 3, 0u), caller.Addresses[v 3])
        Assert.Equal(Based(v 0, 16u), caller.Addresses[v 2])
        Assert.Equal(Based(v 0, 0u), caller.Addresses[v 4])
        Assert.Equal(Based(v 7, 0u), callee.Addresses[v 7])

[<Fact>]
let ``no public type of the validator mentions an origin`` () =
    let types = typeof<ValidatedModule>.Assembly.GetExportedTypes()
    Assert.DoesNotContain(types, fun exported -> exported.Name.Contains "Origin" || exported.Name.Contains "Provenance")

    let fields = FSharp.Reflection.FSharpType.GetRecordFields typeof<FunctionFacts> |> Array.map _.Name
    Assert.Equal<string array>([| "Flow"; "Types"; "Addresses" |], fields)
