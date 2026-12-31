/// Regions that are split, passed through calls and joined again, on both targets.
///
/// Expected results are computed on plain arrays of numbers. Nothing here asks the validator or a
/// backend where a region lies. Every program goes on to use the joined region across the seam.
module Leana.DiffFuzz.Tests.ProvenanceTests

open System.Threading.Tasks
open Leana.LLIR
open Leana.LLIR.Tests.Fixtures
open Leana.DiffFuzz
open Leana.DiffFuzz.Interop
open Leana.DiffFuzz.Tests.Harness
open Leana.DiffFuzz.Tests.Programs
open Xunit

/// The account: eight words, of which the first four are the low half.
[<Literal>]
let private Words = 8

[<Literal>]
let private AccountBytes = 64

let private inputBytes = SealevelInput.DataOffset + AccountBytes

/// An entry that names the halves of the account `low` and `high`, runs `body`, joins them, and
/// swaps the two words at the seam through the joined region.
let private sourceOf (body: string) (helpers: string) : string =
    $"export def {EntryPoint.Symbol} (@1 input : LinearRegion {inputBytes} RW)
          : BitVec 64 × LinearRegion {inputBytes} RW :=
        let (header, data) := split_at input {SealevelInput.DataOffset};
        let (a, data) := load_u64 data 0;
        let (b, data) := load_u64 data 56;
        let (low, high) := split_at data 32;
        {body}
        let data := join low high;
        let (left, data) := load_u64 data 24;
        let (right, data) := load_u64 data 32;
        let data := store_u64 (store_u64 data 24 right) 32 left;
        (0, join header data)
      {helpers}"

let private swapSeam (words: uint64 array) : uint64 array =
    words |> Array.permute (fun index -> if index = 3 then 4 elif index = 4 then 3 else index)

let private compiled (source: string) : Module =
    match Leana.Frontend.Compiler.compile source with
    | Ok validated -> validated.Module
    | Error error -> failwith $"{error}"

let private accounts: uint64 array list =
    (Reference.edgePairs |> List.truncate 40 |> List.map (fun (a, b) -> [| a; 2UL; 3UL; 4UL; 5UL; 6UL; 7UL; b |]))
    @ (Reference.randomWords (4 * Words) |> List.chunkBySize Words |> List.map Array.ofList)

/// `model` gives the account after the body, from its two halves and the words `a` and `b`.
let private behaves (source: string) (model: uint64 array -> uint64 array -> uint64 array * uint64 array) : Task =
    task {
        do!
            accounts
            |> List.map (fun before ->
                let low, high = model before[..3] before[4..]
                words (List.ofArray before), Data(Array.append low high |> swapSeam |> List.ofArray |> words))
            |> agree (compiled source)
    }

let private set (index: int) (value: uint64) (half: uint64 array) : uint64 array = Array.updateAt index value half

// ---- One helper, each half ----

/// A helper `h` on 32 bytes and a scalar, and what it does to four words.
let private helpers: (string * string * (uint64 array -> uint64 -> uint64 array)) list =
    let signature name = $"def {name} (@1 r : LinearRegion 32 RW) (x : BitVec 64) : LinearRegion 32 RW :="
    let h, outer, inner = signature "h", signature "outer", signature "inner"

    [ "identity", $"{h} r", (fun half _ -> half)
      "writes", $"{h} store_u64 r 8 (x * 3)", (fun half x -> set 1 (x * 3UL) half)
      "branches",
      $"{h} if x < 5 then store_u64 r 0 x else if slt x 0 then r else store_u64 r 24 (x + 1)",
      (fun half x ->
          if x < 5UL then set 0 x half
          elif int64 x < 0L then half
          else set 3 (x + 1UL) half)
      "splits",
      $"{h} let (p, q) := split_at r 16; join (store_u64 p 8 x) (store_u64 q 0 (x ^^^ 7))",
      (fun half x -> half |> set 1 x |> set 2 (x ^^^ 7UL))
      "nested",
      $"{h} let r := outer r (x + 1); store_u64 r 0 x
        {outer} if x == 0 then r else inner (inner r x) (x + 2)
        {inner} let (old, r) := load_u64 r 16; store_u64 r 16 (old * 5 + x)",
      (fun half x ->
          let inner x half = set 2 (Array.item 2 half * 5UL + x) half
          let outer x half = if x = 0UL then half else half |> inner x |> inner (x + 2UL)
          half |> outer (x + 1UL) |> set 0 x) ]

let helperNames: objnull array list = helpers |> List.map (fun (name, _, _) -> [| box name |])

[<Theory; MemberData(nameof helperNames)>]
let ``halves rejoin after going through a helper`` (name: string) : Task =
    let _, code, h = helpers |> List.find (fun (known, _, _) -> known = name)

    task {
        do! behaves (sourceOf "let low := h low b;" code) (fun low high -> h low high[3], high)
        do! behaves (sourceOf "let high := h high a;" code) (fun low high -> low, h high low[0])

        do!
            behaves (sourceOf "let high := h high a; let low := h (h low b) 9;" code) (fun low high ->
                h (h low high[3]) 9UL, h high low[0])
    }

// ---- Halves returned as a pair ----

/// The low half is halved by one helper, the pieces are traded by another, and then they rejoin.
/// Their places come only from what the two helpers' bodies show.
[<Fact>]
let ``pieces returned as a pair and traded by a helper rejoin`` () : Task =
    let body =
        "let (p, q) := halve low;
         let p := store_u64 p 0 (a + 1); let q := store_u64 q 8 (b + 2);
         let (q, p) := trade p q;
         let low := join p q;"

    let helpers =
        "def halve (@1 r : LinearRegion 32 RW) : LinearRegion 16 RW × LinearRegion 16 RW := split_at r 16
         def trade (@1 x : LinearRegion 16 RW) (@1 y : LinearRegion 16 RW)
             : LinearRegion 16 RW × LinearRegion 16 RW := (y, x)"

    behaves (sourceOf body helpers) (fun low high ->
        low |> set 0 (low[0] + 1UL) |> set 3 (high[3] + 2UL), high)

// ---- Control flow that converges ----

[<Fact>]
let ``halves rejoin where paths with different calls meet`` () : Task =
    let _, code, h = helpers |> List.find (fun (name, _, _) -> name = "nested")

    let body =
        "let low := if a < b then h low 11 else low;
         let (low, high) := if a == 0 then (h low 1, h high 2) else if b == 1 then (low, h high 3) else (h low 4, high);"

    behaves (sourceOf body code) (fun low high ->
        let a, b = low[0], high[3]
        let low = if a < b then h low 11UL else low

        if a = 0UL then h low 1UL, h high 2UL
        elif b = 1UL then low, h high 3UL
        else h low 4UL, high)

// ---- Register pressure and spills ----

let private factors = [ 3UL .. 22UL ]

/// Twenty products and four pieces of the account stay live across calls, which is more than either
/// target has registers for. The helper needs as many of its own.
[<Fact>]
let ``pieces rejoin when they and their call results are spilled`` () : Task =
    let products operand = factors |> List.map (fun factor -> $"let x{factor} := {operand} * {factor};") |> String.concat " "
    let folded start = factors |> List.map (fun factor -> $"let {start} := ({start} ^^^ x{factor}) + {factor};") |> String.concat " "

    let onA, onX, sum = products "a", products "x", folded "sum"

    let body =
        $"{onA}
          let (p, q) := split_at low 16;
          let (s, t) := split_at high 16;
          let t := busy t b; let p := busy p a; let s := busy s 5; let q := busy q b;
          let sum := b; {sum}
          let low := join p q;
          let high := store_u64 (join s t) 8 sum;"

    let helper =
        $"def busy (@1 r : LinearRegion 16 RW) (x : BitVec 64) : LinearRegion 16 RW :=
            {onX}
            let r := leaf r x;
            let sum := x; {sum}
            store_u64 r 0 sum
          def leaf (@1 r : LinearRegion 16 RW) (x : BitVec 64) : LinearRegion 16 RW := store_u64 r 8 (x - 1)"

    let fold start operand =
        factors |> List.fold (fun sum factor -> (sum ^^^ (operand * factor)) + factor) start

    let source = sourceOf body helper
    let spilled = (compiled source).Functions |> List.filter (fun func -> func.Frame.SpillBytes > 200u)
    Assert.Equal(2, spilled.Length)

    behaves source (fun low high ->
        let a, b = low[0], high[3]
        let busy x = [| fold x x; x - 1UL |]
        Array.append (busy a) (busy b), Array.append (busy 5UL) (busy b) |> set 1 (fold b a))

// ---- Loops, which the source language does not have ----

/// Adds the pass number to word 1 of its region in each of five passes.
let private looping: Function =
    let half = Region(regionOf 32u 8u ReadWrite)

    let latch =
        BranchLoopBack
            { MaxTrips = 5u
              Condition = when64 ULt (use' 13) (lit 5UL)
              Header = goto 1 [ use' 13; use' 12; use' 9 ]
              Exit = goto 3 [ use' 12; use' 9 ] }

    let body =
        [ load64 10 11 8 (lit 8UL)
          Binary(v 14, Alu64, Add, use' 10, use' 2)
          store64 12 11 (lit 8UL) (use' 14)
          Binary(v 13, Alu64, Add, use' 2, lit 1UL) ]

    { func
          1
          [ half ]
          (Single half)
          [ block 0 [ param 0 half; param 1 CuToken ] [] (Branch(goto 1 [ lit 0UL; use' 0; use' 1 ]))
            block 1 [ param 2 bv64; param 3 half; param 4 CuToken ] [] (Branch(goto 2 [ use' 3; use' 4 ]))
            block 2 [ param 8 half; param 9 CuToken ] body latch
            block 3 [ param 15 half; param 16 CuToken ] [] (Return([ use' 15 ], v 16)) ] with
        Visibility = Internal
        Frame = Planner.frameOf [] }

/// Sends either half through the loop, then swaps the words at the seam.
let private loopProgram (lowGoes: bool) : Module =
    let write (body: Body) =
        let low, high, looped = 200, 201, 202
        body.Rename(fun _ region -> split low high region 32u)

        body.Spend(fun thread ->
            CallDirect
                { Results = [ v looped ]
                  Callee = FunctionId 1
                  Arguments = [ use' (if lowGoes then low else high) ]
                  Cu = thread })

        body.Rename(fun whole _ -> if lowGoes then join whole looped high else join whole low looped)
        let left = body.Load(Bits64, lit 24UL)
        let right = body.Load(Bits64, lit 32UL)
        body.Store(Bits64, lit 24UL, right)
        body.Store(Bits64, lit 32UL, left)

    programOf $"loop_{lowGoes}" [ entry AccountBytes [] write; looping ]

[<Theory>]
[<InlineData(true)>]
[<InlineData(false)>]
let ``a half rejoins after a helper with a loop`` (lowGoes: bool) : Task =
    let changed = if lowGoes then 1 else 5

    task {
        do!
            accounts
            |> List.map (fun before ->
                let after = before |> Array.updateAt changed (before[changed] + 10UL) |> swapSeam
                words (List.ofArray before), Data(words (List.ofArray after)))
            |> agree (loopProgram lowGoes)
    }
