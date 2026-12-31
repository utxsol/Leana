/// Calls returning two regions: both r0/r1 and rax/rdx carry linear capabilities, which the caller
/// reads before rejoining them. Expected account words come from the interpreter below.
module Leana.DiffFuzz.Tests.RegionPairTests

open System.Threading.Tasks
open Leana.LLIR
open Leana.LLIR.Tests.Fixtures
open Leana.Codegen.SBPF
open Leana.DiffFuzz
open Leana.DiffFuzz.Interop
open Leana.DiffFuzz.Tests.Harness
open Leana.DiffFuzz.Tests.Programs
open Xunit

[<Literal>]
let private Words = 8

[<Literal>]
let private HalfWords = 4

[<Literal>]
let private WordBytes = 8

/// The low part holds the input's header and first four words, the high part the other four.
let private cut: uint32 = uint32 SealevelInput.DataOffset + uint32 (HalfWords * WordBytes)
let private halfBytes = uint32 (HalfWords * WordBytes)
let private whole: ValueType = inputRegion (Words * WordBytes)
let private low: ValueType = Region(regionOf cut 8u ReadWrite)
let private high: ValueType = Region(regionOf halfBytes 8u ReadWrite)

/// A word's offset inside the part that holds it.
let private inLow (word: int) : Operand = lit (uint64 (SealevelInput.DataOffset + word * WordBytes))
let private inHigh (word: int) : Operand = lit (uint64 ((word - HalfWords) * WordBytes))

let private call (results: int * int) (callee: int) (arguments: int list) (cu: CuThread) : Instruction =
    CallDirect
        { Results = [ v (fst results); v (snd results) ]
          Callee = FunctionId callee
          Arguments = List.map use' arguments
          Cu = cu }

let private returning
    (number: int)
    (parameters: ValueType list)
    (returns: ReturnType)
    (instructions: Instruction list)
    ((first, second): int * int)
    (cu: int)
    : Function =
    let signature = List.mapi param parameters @ [ param parameters.Length CuToken ]
    let code = block 0 signature instructions (Return([ use' first; use' second ], v cu))
    { internalFunction number parameters [] [ code ] with Returns = returns }

/// Both components come from the one register the region arrives in.
let private cutInTwo: Function =
    returning 1 [ whole ] (Pair(low, high)) [ split 2 3 0 cut ] (2, 3) 1

let private cutBackwards: Function =
    returning 1 [ whole ] (Pair(high, low)) [ split 2 3 0 cut ] (3, 2) 1

/// Reads both returned regions, writes w1 = w0 + w4 and w5 = w4 ^ w1, and swaps their return order.
let private touch: Function =
    returning
        2
        [ low; high ]
        (Pair(high, low))
        [ load64 10 11 0 (inLow 0)
          load64 12 13 1 (inHigh 4)
          Binary(v 14, Alu64, Add, use' 10, use' 12)
          store64 15 11 (inLow 1) (use' 14)
          Binary(v 16, Alu64, Xor, use' 12, use' 14)
          store64 17 13 (inHigh 5) (use' 16) ]
        (17, 15)
        2

let private touchModel (words: uint64 array) : unit =
    words[1] <- words[0] + words[4]
    words[5] <- words[4] ^^^ words[1]

/// Passes the results of `touch` on in the other order, so r0 and r1 must trade places.
let private touchAndSwap: Function =
    returning 3 [ low; high ] (Pair(low, high)) [ call (3, 4) 2 [ 0; 1 ] (cuFrom 2 5) ] (4, 3) 5

/// More than the allocator can keep in registers.
[<Literal>]
let private LiveValues = 12

/// Loads and products stay live while the two regions return from `touch`; their mix goes to word 6.
let private touchUnderPressure: Function =
    let products =
        List.init LiveValues (fun index ->
            Binary(v (100 + index), Alu64, Mul, use' 10, lit (uint64 index + 3UL)))

    let mixes =
        List.init LiveValues (fun index ->
            let total = if index = 0 then use' 10 else use' (300 + index - 1)

            [ Binary(v (200 + index), Alu64, Mul, total, lit 31UL)
              Binary(v (300 + index), Alu64, Sub, use' (200 + index), use' (100 + index)) ])
        |> List.concat

    returning
        4
        [ low; high ]
        (Pair(low, high))
        ([ load64 10 11 0 (inLow 0) ]
         @ products
         @ [ call (12, 13) 2 [ 11; 1 ] (cuFrom 2 14) ]
         @ mixes
         @ [ store64 15 12 (inHigh 6) (use' (300 + LiveValues - 1)) ])
        (13, 15)
        14

let private pressureModel (words: uint64 array) : unit =
    let first = words[0]
    touchModel words

    words[6] <-
        List.init LiveValues (fun index -> first * (uint64 index + 3UL))
        |> List.fold (fun total product -> total * 31UL - product) first

/// Cuts the input with function 1, hands the parts to functions 2, 3 and 4 in turn, and joins them.
let private entryOver (results: int * int) : Function =
    let swapped, joined = (22, 23), 40

    entryOf (Words * WordBytes) []
    <| [ block
             0
             [ param 0 whole; param 1 CuToken ]
             [ call results 1 [ 0 ] (cuFrom 1 30)
               call swapped 2 [ 20; 21 ] (cuFrom 30 31)
               call (24, 25) 3 [ 23; 22 ] (cuFrom 31 32)
               call (26, 27) 4 [ 24; 25 ] (cuFrom 32 33)
               join joined 26 27 ]
             (Return([ lit 0UL; use' joined ], v 33)) ]

let private agrees (cutter: Function) (results: int * int) : Task<unit> =
    let program = programOf "region_pairs" [ entryOver results; cutter; touch; touchAndSwap; touchUnderPressure ]
    let compiled = SbpfCompiler.compile (validated program) EntryPoint.Symbol |> orFail
    Assert.True(RandomProgramTests.usesSpillSlots compiled)

    Reference.edges @ Reference.randomWords 32
    |> List.windowed Words
    |> List.map (fun before ->
        let after = Array.ofList before
        touchModel after
        touchModel after
        pressureModel after
        words before, Data(words (List.ofArray after)))
    |> agree program

[<Fact>]
let ``two returned regions keep their places and their contents`` () : Task =
    task { do! agrees cutInTwo (20, 21) }

[<Fact>]
let ``two regions returned in reverse keep their places and their contents`` () : Task =
    task { do! agrees cutBackwards (21, 20) }
