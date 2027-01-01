/// Regions and numbers where the arms of an `if` meet.
module Leana.Frontend.Tests.BranchTests

open Leana.LLIR
open Leana.Frontend
open Leana.Frontend.Tests.OwnershipModel
open Leana.Frontend.Tests.Support
open Xunit

let private definition (body: string) (returns: string) : string =
    $"def f (@1 r : LinearRegion 8 RW) (x : BitVec 64) (w : BitVec 32) : {returns} :=\n{body}\n
      def save (@1 r : LinearRegion 4 RW) (x : BitVec 64) : LinearRegion 4 RW := store_u32 r 0 (trunc32 x)
      def pass (@1 r : LinearRegion 8 RW) : LinearRegion 8 RW := r"

let private toRegion body = definition body "LinearRegion 8 RW"
let private toHalves body = definition body "LinearRegion 4 RW × LinearRegion 4 RW"
let private withScalar body = definition body "BitVec 64 × LinearRegion 8 RW"

// ---- Numbers take their width from either arm ----

/// Pairs of arms of which one has a number and the other shows its width.
let numberRows: objnull array list =
    [ "(1, r)", "load_u64 r 0"
      "(1, r)", "(x, r)"
      "(1, r)", "let (y, r) := load_u64 r 0; (y, r)"
      "(1, r)", "let y := x; let r := pass r; (y + 1, r)"
      "let r := store_u64 r 0 x; (1, r)", "load_u64 r 0"
      "(let z := x; 1, r)", "(x, r)"
      "(1, r)", "if x == 1 then (2, r) else (shl x 1, r)"
      "if x == 1 then (2, r) else (3, r)", "(zext w, r)" ]
    |> List.map (fun (number, known) -> [| box number; box known |])

[<Theory; MemberData(nameof numberRows)>]
let ``a number gets its width from the other arm, whichever comes first`` (number: string, known: string) =
    withScalar $"let (y, r) := if x == 0 then {number} else {known}; (y, r)" |> accept |> ignore
    withScalar $"let (y, r) := if x == 0 then {known} else {number}; (y, r)" |> accept |> ignore

[<Fact>]
let ``a number in a nested let gets its width too`` () =
    let either first second = withScalar $"let y := if x == 0 then {first} else {second}; (y, r)"
    accept (either "(let q := x; 1)" "(let t := x; t)") |> ignore
    accept (either "(let t := x; t)" "(let q := x; 1)") |> ignore
    // An inner name hides an outer one, whose width does not count.
    rejects 2 25 (NumberTooWide(4294967296UL, Bits32)) (either "4294967296" "(let x := w; x)")

[<Fact>]
let ``each number of a pair gets its width from where that is known`` () =
    let source =
        "def f (x : BitVec 64) (w : BitVec 32) : BitVec 64 :=
           let (a, b) := if x == 0 then (1, w) else (x, 2); a + zext b"

    accept source |> ignore

[<Fact>]
let ``a number whose width no arm shows is still refused`` () =
    let source = withScalar "let (y, r) := if x == 0 then (1, r) else (2, r); (y, r)"
    rejects 2 31 NumberNeedsType source

[<Fact>]
let ``the second arm must have the types of the first`` () =
    let mismatch = WrongType(Scalar Bits64, Scalar Bits32)
    withScalar "let (x, r) := if x == 0 then load_u64 r 0 else (w, r); (x, r)" |> rejects 2 49 mismatch
    withScalar "let (x, r) := if x == 0 then (x, r) else (w, r); (x, r)" |> rejects 2 43 mismatch

    toRegion "let (a, b) := split_at r 4; let (a, b) := if x == 0 then (a, b) else (let r := join a b; split_at r 2); join a b"
    |> rejects 2 90 (WrongType(regionType 4u ReadWrite, regionType 2u ReadWrite))

[<Theory; InlineData("slt"); InlineData("sle"); InlineData("sgt"); InlineData("sge")>]
let ``a signed comparison outside a condition is named as such`` (name: string) =
    withScalar $"let c := {name} x 1; (c, r)" |> rejects 2 10 (ComparisonOutsideCondition name)
    withScalar $"let c := {name}; (c, r)" |> rejects 2 10 (ComparisonOutsideCondition name)
    withScalar $"({name} x 1, r)" |> rejects 2 2 (ComparisonOutsideCondition name)

// ---- Regions keep their place, whatever the arms do in between ----

let acceptedRows: objnull array list =
    [ // One arm calls, and nothing is joined.
      toHalves "let (a, b) := split_at r 4; let a := if x == 0 then save a x else a; (a, b)"
      toHalves "let (a, b) := split_at r 4; let a := if x == 0 then a else save a x; (a, b)"
      // Pieces that lie apart, with one in between that is used on its own.
      toRegion
          "let (a, rest) := split_at r 2; let (b, c) := split_at rest 4;
           let b := if x == 0 then save b x else b; join (join a b) c"
      toRegion
          "let (a, rest) := split_at r 2; let (b, c) := split_at rest 4;
           let b := if x == 0 then save b x else b; join a (join b c)"
      // Pieces made from right to left, so that their order in memory is not that of their names.
      toRegion
          "let (rest, d) := split_at r 6; let (rest, c) := split_at rest 4; let (a, b) := split_at rest 2;
           let c := if x == 0 then store_u8 c 0 1 else c; join (join a b) (join c d)"
      // Empty pieces at the start, in the middle and at the end.
      toRegion
          "let (none, r) := split_at r 0; let (r, end) := split_at r 8; let (a, b) := split_at r 4;
           let (gap, b) := split_at b 0; let b := if x == 0 then save b x else b;
           join (join none (join a gap)) (join b end)"
      // A joined region starts where its low part did.
      toRegion
          "let (a, rest) := split_at r 2; let (b, c) := split_at rest 2; let (c, d) := split_at c 2;
           let bc := if x == 0 then join b c else join b (store_u8 c 0 1); join (join a bc) d"
      // Both arms put two pieces in the other order, by name only.
      toRegion
          "let (a, b) := split_at r 4; let (b, a) := if x == 0 then (b, a) else (b, save a x); join a b" ]
    |> List.map (fun source -> [| box source |])

[<Theory; MemberData(nameof acceptedRows)>]
let ``pieces that every path leaves in place can be used together`` (source: string) = accept source |> ignore

/// A reason, without its offsets and places.
let private kindOf (reason: PartsApart) : string =
    match reason with
    | SeparateOrigins -> "separate"
    | WrongLayout(misplacement, _, _) -> $"{misplacement}"
    | LostTrack(_, _) -> "lost"
    | LostAtTwoPlaces(_, _) -> "two places"
    | NotOnAllPaths _ -> "not on all paths"
    | AnalysisTooLarge _ -> "too large"

let refusedRows: objnull array list =
    [ // Only one arm swaps.
      toRegion "let (a, b) := split_at r 4; let (a, b) := if x == 0 then (a, b) else (b, a); join a b", "not on all paths"
      toRegion "let (a, b) := split_at r 4; let (a, b) := if x == 0 then (b, a) else (a, b); join a b", "not on all paths"
      // Both do.
      toRegion "let (a, b) := split_at r 4; let (a, b) := if x == 0 then (b, a) else (b, a); join a b", "WrongOrder"
      // A gap, and an overlap in the order.
      toRegion
          "let (a, rest) := split_at r 2; let (b, c) := split_at rest 4;
           let b := if x == 0 then save b x else b; join (join a c) b",
      "Gap"
      // An empty piece from the end does not go in front.
      toRegion "let (r, end) := split_at r 8; let r := if x == 0 then pass r else r; join end r", "WrongOrder"
      toRegion "let (none, r) := split_at r 0; let r := if x == 0 then pass r else r; join r none", "WrongOrder"
      // What is in front of the high part is not in front of the whole.
      toRegion
          "let (a, rest) := split_at r 2; let (b, c) := split_at rest 2;
           let bc := if x == 0 then join b c else join b c; let (b, c) := split_at bc 2; join (join a c) b",
      "Gap" ]
    |> List.map (fun (source, reason) -> [| box source; box reason |])

[<Theory; MemberData(nameof refusedRows)>]
let ``pieces that some path leaves apart cannot be joined`` (source: string, reason: string) =
    match Compiler.compile source with
    | Ok _ -> Assert.Fail "accepted"
    | Error { Fault = PartsNotAdjacent(_, _, actual) } -> Assert.Equal(reason, kindOf actual)
    | Error error -> Assert.Fail $"{error}"

// ---- Random programs ----

[<Literal>]
let private RandomPrograms = 1500

let private sourceOf (program: Program) : string =
    $"def f (@1 p0 : LinearRegion {RegionBytes} RW) (a : BitVec 64) : LinearRegion {RegionBytes} RW :=
        {bodyOf program}
        p{program.Result}
      {helpersOf program}"

let private verdictOf (source: string) : Result<Verdict, FrontendError> =
    match Compiler.compile source with
    | Ok _ -> Ok Accepted
    | Error { Fault = PartsNotAdjacent _ } -> Ok NotNeighbours
    | Error { Fault = LinearValueUsedTwice _ } -> Ok UsedTwice
    | Error { Fault = LinearValueUnused _ } -> Ok Unused
    | Error other -> Error other

[<Fact>]
let ``random programs are accepted or refused as the ownership model says`` () =
    let programs = List.init RandomPrograms generate

    for seed, program in List.indexed programs do
        let source = sourceOf program
        let actual = verdictOf source
        Assert.True((actual = Ok program.Verdict), $"seed {seed}: expected {program.Verdict}, got {actual} for\n{source}")

    // Each verdict must come up often enough to mean something.
    let count verdict = programs |> List.filter (fun program -> program.Verdict = verdict) |> List.length
    Assert.InRange(count Accepted, 500, RandomPrograms)
    Assert.InRange(count NotNeighbours, 100, RandomPrograms)
    Assert.InRange(count UsedTwice, 30, RandomPrograms)
    Assert.InRange(count Unused, 10, RandomPrograms)
