/// What accepted programs become in LLIR.
module Leana.Frontend.Tests.StructureTests

open Leana.LLIR
open Leana.Frontend
open Leana.Frontend.Tests.Support
open Xunit

let private binaryOf (parameters: string) (width: int) (body: string) =
    onlyFunction $"def f {parameters} : BitVec {width} := {body}"
    |> instructions
    |> List.map (fun instruction ->
        match instruction with
        | Binary(_, width, operator, left, right) -> width, operator, left, right
        | other -> failwith $"unexpected {other}")

let private two = "(a : BitVec 64) (b : BitVec 64)"
let private two32 = "(a : BitVec 32) (b : BitVec 32)"

let private entryValues (func: Function) : Operand list =
    func.Blocks.Head.Parameters |> List.map (fun parameter -> Value parameter.Id)

[<Fact>]
let ``a function keeps its name, visibility, signature and profile`` () =
    let compiled = accept Sample
    let entry = functionNamed "entry" compiled
    Assert.Equal(PortableDual, compiled.Module.Profile)
    Assert.Equal(ExportedEntrypoint, entry.Visibility)
    Assert.Equal<ValueType list>([ regionType 32u ReadWrite ], entry.Parameters)
    Assert.Equal(Pair(Scalar Bits64, regionType 32u ReadWrite), entry.Returns)
    Assert.Equal(Internal, (functionNamed "mix" compiled).Visibility)

let binaryCases: objnull array list =
    cases
        [ ("a + b", Add)
          ("a - b", Sub)
          ("a * b", Mul)
          ("a &&& b", And)
          ("a ||| b", Or)
          ("a ^^^ b", Xor)
          ("shl a b", Shl)
          ("lshr a b", LShr)
          ("ashr a b", AShr) ]

[<Theory; MemberData(nameof binaryCases)>]
let ``each binary operation keeps its operands in order at both widths`` (body: string, operator: BinaryOp) =
    for parameters, bits, width in [ two, 64, Alu64; two32, 32, Alu32 ] do
        let func = onlyFunction $"def f {parameters} : BitVec {bits} := {body}"

        match instructions func, entryValues func with
        | [ Binary(_, actualWidth, actual, left, right) ], a :: b :: _ ->
            Assert.Equal((width, operator, a, b), (actualWidth, actual, left, right))
        | other, _ -> Assert.Fail $"unexpected {other}"

[<Theory>]
[<InlineData("a / 7", true)>]
[<InlineData("a % 7", false)>]
let ``division by a non-zero number is unsigned division`` (body: string, divides: bool) =
    match binaryOf "(a : BitVec 64)" 64 body with
    | [ Alu64, operator, _, Literal 7UL ] -> Assert.Equal((if divides then UDivNz else URemNz), operator)
    | other -> Assert.Fail $"unexpected {other}"

[<Fact>]
let ``a branch that excludes zero allows division by a variable`` () =
    let func = onlyFunction $"def f {two} : BitVec 64 := if b != 0 then a / b else 0"
    Assert.Contains(instructions func, fun item -> item.IsBinary)

[<Fact>]
let ``operators bind as in Lean and associate to the left`` () =
    let operators body = binaryOf two 64 body |> List.map (fun (_, operator, _, _) -> operator)
    Assert.Equal<BinaryOp list>([ Mul; Add; And; Xor; Or ], operators "a ||| b ^^^ a &&& b + a * b")
    Assert.Equal<BinaryOp list>([ Mul; Add; And; Xor; Or ], operators "a * b + a &&& b ^^^ a ||| b")

    let func = onlyFunction $"def f {two} : BitVec 64 := a - b - 1"

    match instructions func with
    | [ Binary(first, _, Sub, _, _); Binary(_, _, Sub, left, Literal 1UL) ] -> Assert.Equal(Value first, left)
    | other -> Assert.Fail $"unexpected {other}"

[<Fact>]
let ``negation and complement bind tighter than operators`` () =
    match onlyFunction "def f (a : BitVec 32) : BitVec 32 := -a + ~~~a" |> instructions with
    | [ Unary(negated, Alu32, Neg, _); Unary(inverted, Alu32, Not, _); Binary(_, Alu32, Add, left, right) ] ->
        Assert.Equal((Value negated, Value inverted), (left, right))
    | other -> Assert.Fail $"unexpected {other}"

let comparisonCases: objnull array list =
    cases
        [ ("a == b", Eq)
          ("a != b", Ne)
          ("a < b", ULt)
          ("a <= b", ULe)
          ("a > b", UGt)
          ("a >= b", UGe)
          ("slt a b", SLt)
          ("sle a b", SLe)
          ("sgt a b", SGt)
          ("sge a b", SGe) ]

[<Theory; MemberData(nameof comparisonCases)>]
let ``each comparison keeps its operands in order at both widths`` (condition: string, comparison: Comparison) =
    for parameters, width in [ two, Alu64; two32, Alu32 ] do
        let func = onlyFunction $"def f {parameters} : BitVec 64 := if {condition} then 1 else 2"

        match func.Blocks.Head.Terminator, entryValues func with
        | BranchIf(actual, whenTrue, _), a :: b :: _ ->
            Assert.Equal(
                { Width = width
                  Comparison = comparison
                  Left = a
                  Right = b },
                actual
            )

            let taken = func.Blocks |> List.find (fun block -> block.Id = whenTrue.Target)

            match taken.Terminator with
            | Branch edge -> Assert.Equal(Literal 1UL, edge.Arguments.Head)
            | other -> Assert.Fail $"unexpected {other}"
        | other, _ -> Assert.Fail $"unexpected {other}"

[<Theory>]
[<InlineData("def f (a : BitVec 32) : BitVec 32 := 0xffffffff + a")>]
[<InlineData("def f (a : BitVec 32) : BitVec 64 := zext (0xffffffff + a)")>]
[<InlineData("def f (a : BitVec 32) : BitVec 64 := if 0xffffffff == a then 1 else 0")>]
[<InlineData("def f (a : BitVec 32) : BitVec 64 := let x := 1 + a; zext x")>]
[<InlineData("def f (a : BitVec 32) : BitVec 64 := zext (if a == 0 then 1 else a)")>]
[<InlineData("def g : BitVec 32 := 7 def f : BitVec 64 := zext (1 + g)")>]
[<InlineData("def f (a : BitVec 64) : BitVec 64 := zext (1 + shl (trunc32 a) 3)")>]
[<InlineData("def f : BitVec 64 := zext ((1 : BitVec 32) + 2)")>]
let ``a number takes its width from what stands next to it`` (source: string) = accept source |> ignore

[<Fact>]
let ``conversions of numbers are folded`` () =
    let func = onlyFunction "def f : BitVec 64 := zext (trunc8 0x1ff)"
    Assert.Empty(instructions func)

    match func.Blocks.Head.Terminator with
    | Return(values, _) -> Assert.Equal<Operand list>([ Literal 0xffUL ], values)
    | other -> Assert.Fail $"unexpected {other}"

[<Theory>]
[<InlineData(8, "zext x")>]
[<InlineData(16, "zext x")>]
[<InlineData(32, "zext x")>]
[<InlineData(64, "x")>]
let ``loads and stores exist at every width`` (bits: int, widened: string) =
    let func =
        onlyFunction
            $"def f (@1 r : LinearRegion 16 RW) : BitVec 64 × LinearRegion 16 RW :=
                let (x, r) := load_u{bits} r 4; ({widened}, store_u{bits} r 8 x)"

    let loads = instructions func |> List.choose (fun i -> match i with RegionLoad load -> Some load | _ -> None)
    let stores = instructions func |> List.choose (fun i -> match i with RegionStore store -> Some store | _ -> None)
    let load, store = List.exactlyOne loads, List.exactlyOne stores
    Assert.Equal((bits, bits), (Widths.bits load.Width, Widths.bits store.Width))
    Assert.Equal((Literal 4UL, Literal 8UL), (load.Offset, store.Offset))
    Assert.Equal((load.RegionOut, Value load.Result), (store.Region, store.Source))

[<Fact>]
let ``a branch bounds a variable offset`` () =
    accept
        "def f (@1 r : LinearRegion 8 R) (i : BitVec 32) : BitVec 64 × LinearRegion 8 R :=
           if i < 8 then let (x, r) := load_u8 r i; (zext x, r) else (0, r)"

[<Fact>]
let ``split and join become one instruction each on the same region`` () =
    let func =
        onlyFunction
            "def f (@1 r : LinearRegion 24 RW) : LinearRegion 24 RW :=
               let (low, high) := split_at r 8; join low high"

    match instructions func with
    | [ RegionSplit split; RegionJoin join ] ->
        Assert.Equal(8u, split.At)
        Assert.Equal((split.Low, split.High), (join.Low, join.High))
    | other -> Assert.Fail $"unexpected {other}"

let private targets (func: Function) : Edge list =
    func.Blocks |> List.collect (fun block -> Operations.edges block.Terminator)

[<Fact>]
let ``unrelated regions cross a branch as separate block arguments`` () =
    let func =
        onlyFunction
            "def f (@1 r : LinearRegion 8 RW) (@1 s : LinearRegion 16 RW) (c : BitVec 64)
                 : LinearRegion 8 RW × LinearRegion 16 RW :=
               let r := if c == 0 then r else store_u64 r 0 c;
               (r, s)"

    Assert.All(targets func, (fun edge -> Assert.Equal(3, edge.Arguments.Length)))
    Assert.DoesNotContain(instructions func, fun item -> item.IsRegionJoin)

[<Fact>]
let ``halves of a region can still be joined after a branch`` () =
    let func =
        onlyFunction
            "def f (@1 r : LinearRegion 24 RW) (c : BitVec 64) : LinearRegion 24 RW :=
               let (low, rest) := split_at r 8;
               let (middle, high) := split_at rest 8;
               let middle := if c == 0 then middle else store_u64 middle 0 c;
               join (join low middle) high"

    Assert.All(targets func, (fun edge -> Assert.Equal(4, edge.Arguments.Length)))

[<Fact>]
let ``an arm may split, join and return the region`` () =
    accept
        "def f (@1 r : LinearRegion 16 RW) (c : BitVec 64) : BitVec 64 × LinearRegion 16 RW :=
           let (low, high) := split_at r 8;
           if c < 5 then
             let (x, low) := load_u64 low 0;
             (x, join low high)
           else if c < 9 then
             (c, join low (store_u64 high 0 c))
           else
             (0, join low high)"

[<Fact>]
let ``calls pass arguments in order and thread the compute-unit token`` () =
    let compiled =
        accept
            "def f (a : BitVec 64) : BitVec 64 := g (g a 1) 2
             def g (a : BitVec 64) (b : BitVec 64) : BitVec 64 := a - b"

    let g = functionNamed "g" compiled

    match functionNamed "f" compiled |> instructions with
    | [ CallDirect first; CallDirect second ] ->
        Assert.Equal((g.Id, g.Id), (first.Callee, second.Callee))
        Assert.Equal<Operand list>([ Value first.Results.Head; Literal 2UL ], second.Arguments)
        Assert.Equal(first.Cu.Returned, second.Cu.Taken)
    | other -> Assert.Fail $"unexpected {other}"

[<Fact>]
let ``claims cover the callees`` () =
    let compiled = accept Sample
    let claims name = (functionNamed name compiled).Claims
    let entry = claims "entry"
    Assert.Equal(2u, entry.MaxCallDepth)
    Assert.True(entry.MaxCu > 2UL * (claims "mix").MaxCu + (claims "largest").MaxCu)
    Assert.True(entry.MaxCumulativeStack > (functionNamed "entry" compiled).Frame.FrameBytes)

[<Fact>]
let ``the same source always gives the same module`` () =
    Assert.Equal((accept Sample).Module, (accept Sample).Module)

// ---- Split regions through calls ----

let private throughHelper (helper: string) (calls: string) : string =
    $"def main (@1 r : LinearRegion 32 RW) (a : BitVec 64) : LinearRegion 32 RW :=
        let (low, high) := split_at r 16;
        {calls}
        join low high
      def touch (@1 r : LinearRegion 16 RW) (a : BitVec 64) : LinearRegion 16 RW := {helper}
      def write (@1 r : LinearRegion 16 RW) (a : BitVec 64) : LinearRegion 16 RW := store_u64 r 8 a"

let helperRows: objnull array list =
    [ for helper in
          [ "r"
            "store_u64 r 0 a"
            "if a == 0 then r else store_u64 r 0 a"
            "let (x, y) := split_at r 4; join x y"
            "write (write r a) 1"
            "if a < 5 then write r a else r" ] do
          for calls in
              [ "let low := touch low a;"
                "let high := touch high a;"
                "let low := touch low a; let high := touch high a;"
                "let high := touch (touch high a) 2; let low := touch low a;"
                "let low := if a == 3 then touch low a else low;"
                "let (low, high) := if a == 3 then (touch low a, high) else (low, touch high a);" ] do
              [| box helper; box calls |] ]

[<Theory; MemberData(nameof helperRows)>]
let ``halves passed through calls can be joined again`` (helper: string, calls: string) =
    accept (throughHelper helper calls)
