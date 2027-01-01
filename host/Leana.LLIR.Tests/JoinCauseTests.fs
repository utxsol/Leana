/// Every reason a join is refused for, with the two values the error names.
module Leana.LLIR.Tests.JoinCauseTests

open Leana.LLIR
open Leana.LLIR.Tests.Fixtures
open Xunit

let private rw length : ValueType = Region(regionOf length 8u ReadWrite)

let private refused (low: int) (high: int) (cause: JoinCause) (target: Function) : unit =
    target |> rejectsFunction (JoinNotAdjacent(v low, v high, cause))

/// Runs `code` on a region that is value 0, and stops before the pieces are accounted for.
let private on (length: uint32) (code: Instruction list) : Function =
    straight [ rw length ] (Single(rw length)) code (TrapAbort 0u)

let private bytes (offset: int64) (length: uint32) : Extent = { Offset = offset; Length = length }

// ---- Known layouts that are wrong ----

[<Fact>]
let ``parts in the wrong order`` () =
    on 8u [ split 1 2 0 4u; join 3 2 1 ]
    |> refused 2 1 (Misplaced(WrongOrder, bytes 4L 4u, bytes 0L 4u))

[<Fact>]
let ``parts with a gap between them`` () =
    on 16u [ split 1 2 0 4u; split 3 4 2 4u; join 5 1 4 ]
    |> refused 1 4 (Misplaced(Gap, bytes 0L 4u, bytes 8L 8u))

/// Live regions share no bytes, so only an empty one can lie inside another.
[<Fact>]
let ``a part that starts inside the other`` () =
    on 8u [ split 1 2 0 4u; split 3 4 2 0u; join 5 1 4; join 6 5 3 ]
    |> refused 5 3 (Misplaced(Overlap, bytes 0L 8u, bytes 4L 0u))

/// Two parts that start at one place are neighbours only if the low one is empty.
[<Fact>]
let ``the longer of two parts at one place cannot come first`` () =
    on 8u [ split 1 2 0 4u; split 3 4 2 0u; join 5 4 3 ]
    |> refused 4 3 (Misplaced(WrongOrder, bytes 4L 4u, bytes 4L 0u))

// ---- Nothing relates the two ----

/// `def g (@1 x : LinearRegion 4 RW) (@1 y : LinearRegion 4 RW) : LinearRegion 8 RW := join x y`.
/// Refused for good: nothing in the signature says where the two lie.
[<Fact>]
let ``two parameters of a function are unrelated`` () =
    straight [ rw 4u; rw 4u ] (Single(rw 8u)) [ join 2 0 1 ] (ret [ use' 2 ])
    |> refused 0 1 Unrelated

// ---- Lost where paths meet ----

let private quarters: ValueType list = List.replicate 4 (rw 16u)

/// Block `number`, whose parameters are the four pieces and the CuToken, numbered from `first`.
let private holding number (first: int) code terminator : Block =
    let pieces = quarters |> List.mapi (fun index valueType -> param (first + index) valueType)
    block number (pieces @ [ param (first + 4) CuToken ]) code terminator

let private passing (target: int) (pieces: int list) (cu: int) : Terminator =
    Branch(goto target (List.map use' pieces @ [ use' cu ]))

let private either (first: int) (cu: int) (pieces: int list) : Terminator =
    let arguments = List.map use' pieces @ [ use' cu ]
    BranchIf(when64 Eq (lit 0UL) (lit 1UL), goto first arguments, goto (first + 1) arguments)

/// Splits 64 bytes into four pieces, and lets block 3 get them from blocks 1 and 2 as values 20 to
/// 23, in `order` when it comes from block 2.
let private merged (order: int list) (after: Block list) : Function =
    let cuts = [ split 1 2 0 32u; split 3 4 1 16u; split 5 6 2 16u ]
    let entry = block 0 [ param 0 (rw 64u); param 9 CuToken ] cuts (either 1 9 [ 3; 4; 5; 6 ])
    let other = order |> List.map (fun piece -> 15 + piece)

    func
        0
        [ rw 64u ]
        (Single(rw 64u))
        ([ entry
           holding 1 10 [] (passing 3 [ 10; 11; 12; 13 ] 14)
           holding 2 15 [] (passing 3 other 19) ]
         @ after)

[<Fact>]
let ``paths that bring different places lose them`` () =
    merged [ 1; 0; 2; 3 ] [ holding 3 20 [ join 30 20 21 ] (TrapAbort 0u) ]
    |> refused 20 21 (PlaceLost(LowPart, AtMerge(bb 3)))

[<Fact>]
let ``the second part can be the lost one`` () =
    // Only the second piece differs between the paths.
    merged [ 0; 2; 1; 3 ] [ holding 3 20 [ join 30 20 21 ] (TrapAbort 0u) ]
    |> refused 20 21 (PlaceLost(HighPart, AtMerge(bb 3)))

/// Block 3 forks again. One arm joins two pieces and splits them where they were, so block 6 gets
/// the same bytes counted from another piece.
[<Fact>]
let ``pieces joined and split again on one of two later paths are refused`` () =
    let again = [ join 60 40 41; split 61 62 60 16u ]

    let after =
        [ holding 3 20 [] (either 4 24 [ 20; 21; 22; 23 ])
          holding 4 30 [] (passing 6 [ 30; 31; 32; 33 ] 34)
          holding 5 40 again (passing 6 [ 61; 62; 42; 43 ] 44)
          holding 6 50 [ join 70 50 51 ] (TrapAbort 0u) ]

    merged [ 2; 3; 0; 1 ] after |> refused 40 41 (PlaceLost(LowPart, AtMerge(bb 3)))

// ---- Lost around a loop, or in a call ----

/// Two halves go round a loop that hands them back swapped. They are joined inside it.
[<Fact>]
let ``a loop that does not keep a place loses it`` () =
    let latch =
        BranchLoopBack
            { MaxTrips = 3u
              Condition = when64 ULt (use' 13) (lit 3UL)
              Header = goto 1 [ use' 13; use' 16; use' 15; use' 12 ]
              Exit = goto 2 [ use' 16; use' 15; use' 12 ] }

    let again =
        [ Binary(v 13, Alu64, Add, use' 8, lit 1UL); join 14 10 11; split 15 16 14 16u ]

    func
        0
        [ rw 32u ]
        (Single(rw 32u))
        [ block 0 [ param 0 (rw 32u); param 9 CuToken ] [ split 1 2 0 16u ]
          <| Branch(goto 1 [ lit 0UL; use' 1; use' 2; use' 9 ])
          block 1 [ param 8 bv64; param 30 (rw 16u); param 31 (rw 16u); param 32 CuToken ] []
          <| Branch(goto 3 [ use' 30; use' 31; use' 32 ])
          block 3 [ param 10 (rw 16u); param 11 (rw 16u); param 12 CuToken ] again latch
          block 2 [ param 20 (rw 16u); param 21 (rw 16u); param 22 CuToken ] [] (TrapAbort 0u) ]
    |> refused 10 11 (PlaceLost(LowPart, AtLoop(bb 1)))

/// Function 1: takes a region and never returns it.
let private diverges (valueType: ValueType) : Function =
    { straight [ valueType ] (Single valueType) [] (TrapAbort 0u) with
        Id = FunctionId 1
        Name = "f1" }

[<Fact>]
let ``a callee that shows no place for its result loses it`` () =
    let body =
        [ split 1 2 0 16u
          CallDirect
              { Results = [ v 3 ]
                Callee = FunctionId 1
                Arguments = [ use' 1 ]
                Cu = cuFrom Cu 91 }
          join 4 3 2 ]

    let main = straight [ rw 32u ] (Single(rw 32u)) body (Return([ use' 4 ], v 91))

    moduleOf [ main; diverges (rw 16u) ]
    |> rejects (JoinNotAdjacent(v 3, v 2, PlaceLost(LowPart, AtCall(FunctionId 1))))

[<Fact>]
let ``a place lost in a call is blamed there, not where paths meet later`` () =
    let regions = [ use' 3; use' 2; use' 91 ]
    let held first = [ param first (rw 16u); param (first + 1) (rw 16u); param (first + 2) CuToken ]
    let onward low high cu = Branch(goto 3 [ use' low; use' high; use' cu ])

    let met =
        [ block 1 (held 10) [] (onward 10 11 12)
          block 2 (held 15) [] (onward 16 15 17)
          block 3 (held 20) [ join 30 20 21 ] (TrapAbort 0u) ]

    let main =
        func
            0
            [ rw 32u; bv64 ]
            (Single(rw 32u))
            ([ block
                   0
                   [ param 0 (rw 32u); param 9 bv64; param Cu CuToken ]
                   [ split 1 2 0 16u
                     CallDirect
                         { Results = [ v 3 ]
                           Callee = FunctionId 1
                           Arguments = [ use' 1 ]
                           Cu = cuFrom Cu 91 } ]
                   (BranchIf(when64 Eq (use' 9) (lit 0UL), goto 1 regions, goto 2 regions)) ]
             @ met)

    moduleOf [ main; diverges (rw 16u) ]
    |> rejects (JoinNotAdjacent(v 20, v 21, PlaceLost(LowPart, AtCall(FunctionId 1))))
