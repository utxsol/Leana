/// Hostile modules: each of these was once accepted, mispriced or crashed the validator.
module Leana.LLIR.Tests.HardeningTests

open Leana.LLIR
open Leana.LLIR.Tests.Fixtures
open Xunit

let private identity: Function = straight [ bv64 ] (Single bv64) [] (ret [ use' 0 ])

// ---- Loops ----

/// A block that adds one to `counter` and goes back to block 1 while the sum is below ten.
let private latch number cu next counter (carried: Operand list -> Operand list) : Block =
    block
        number
        [ param cu CuToken ]
        [ Binary(v next, Alu64, Add, use' counter, lit 1UL) ]
        (BranchLoopBack
            { MaxTrips = 10u
              Condition = when64 ULt (use' next) (lit 10UL)
              Header = goto 1 (carried [ use' next ] @ [ use' cu ])
              Exit = goto 4 [ use' cu ] })

[<Fact>]
let ``two loops cannot share a header`` () =
    // Each latch passes its own check, but resetting the other counter lets them alternate forever.
    func
        0
        []
        (Single bv64)
        [ block 0 [ param 0 CuToken ] [] (Branch(goto 1 [ lit 0UL; lit 0UL; use' 0 ]))
          block
              1
              [ param 1 bv64; param 2 bv64; param 3 CuToken ]
              []
              (BranchIf(when64 Eq (use' 1) (lit 0UL), goto 2 [ use' 3 ], goto 3 [ use' 3 ]))
          latch 2 4 5 1 (fun next -> next @ [ lit 0UL ])
          latch 3 6 7 2 (fun next -> lit 0UL :: next)
          block 4 [ param 8 CuToken ] [] (Return([ lit 0UL ], v 8)) ]
    |> rejectsFunction (LoopHeaderShared(bb 1))

[<Fact>]
let ``a block that only goes round an inner loop is charged to the outer loop`` () =
    // h1 and h2 are nested headers. q follows the outer latch p and leads back to h2 through l2.
    let forward =
        Map.ofList
            [ "e", [ "h1" ]
              "h1", [ "h2" ]
              "h2", [ "p"; "a" ]
              "a", [ "l2" ]
              "p", [ "q" ]
              "q", [ "l2" ]
              "l2", [ "x" ] ]

    let worst =
        WorstCase.cost
            { Order = [ "e"; "h1"; "h2"; "p"; "a"; "q"; "l2"; "x" ]
              Forward = fun node -> forward.TryFind node |> Option.defaultValue []
              Cost = fun _ -> 1000UL
              Loops =
                [ { Header = "h1"; Latch = "p"; MaxTrips = 10UL }
                  { Header = "h2"; Latch = "l2"; MaxTrips = 10UL } ] }

    // Ten outer passes of ten inner passes through h2, p, q and l2 alone run 304 blocks.
    Assert.True(worst >= 304_000UL, $"{worst} is below a path the graph can take")

// ---- Frames ----

[<Fact>]
let ``slot identifiers must be unique`` () =
    identity
    |> withSlots [ slot 0 64u 16u; slot 1 16u 16u; slot 0 8u 8u ]
    |> rejectsFunction (DuplicateSlot(SlotId 0))

[<Fact>]
let ``an oversized slot is rejected before anything walks its bytes`` () =
    let size = 0x8000_0000u

    straight
        [ bv64 ]
        (Single bv64)
        [ StackAlloc(v 1, SlotId 0)
          StackAsRegion(v 2, v 1)
          MemSet
              { DestinationOut = v 3
                Destination = v 2
                Fill = lit 0UL
                Length = size
                Cu = cuFrom Cu 91 }
          StackFree(v 3) ]
        (Return([ use' 0 ], v 91))
    |> withSlots [ slot 0 size 8u ]
    |> rejectsFunction (FrameTooLarge size)

// ---- Module shape ----

[<Fact>]
let ``a module needs a function`` () = rejects EmptyModule (moduleOf [])

[<Theory>]
[<InlineData("")>]
[<InlineData(".rodata.0")>]
[<InlineData("a b")>]
let ``an extern symbol must be an identifier`` (name: string) =
    rejects
        (InvalidExternSymbol name)
        { moduleOf [ identity ] with
            Profile = NativeX64Ext
            ExternSymbols = [ name ] }

[<Theory>]
[<InlineData(0x8000_0000u, 2147483649UL)>]
[<InlineData(0xFFFF_FFF8u, 4294967289UL)>]
let ``read-only data far from the start is rejected`` (offset: uint32, finish: uint64) =
    let symbol =
        { Id = RodataId 0
          Name = "k"
          Offset = offset
          Align = 8u
          Bytes = [ 1uy ] }

    rejects (RodataTooLarge finish) { moduleOf [ identity ] with Rodata = [ symbol ] }

[<Fact>]
let ``a pair returns a region second`` () =
    straight [ bv64 ] (Pair(bv64, bv64)) [] (ret [ use' 0; use' 0 ])
    |> rejectsFunction (NotASignatureType bv64)

// ---- Size limits ----

[<Fact>]
let ``a module has a bounded number of functions`` () =
    let functions =
        List.init (Limits.MaxFunctions + 1) (fun index ->
            { identity with
                Id = FunctionId index
                Name = $"f{index}" })

    rejects (TooManyFunctions functions.Length) (moduleOf functions)

[<Fact>]
let ``a function has a bounded number of blocks`` () =
    let count = Limits.MaxBlocks + 1
    let blocks = List.init count (fun index -> block index [] [] (Branch(goto (index + 1) [])))

    func 0 [] (Single bv64) blocks |> rejectsFunction (TooManyBlocks count)

[<Fact>]
let ``a function has a bounded number of instructions`` () =
    let count = Limits.MaxInstructions + 1
    let adds = List.init count (fun index -> Binary(v (100 + index), Alu64, Add, use' 0, lit 1UL))

    straight [ bv64 ] (Single bv64) adds (ret [ use' 0 ])
    |> rejectsFunction (TooManyInstructions count)

[<Fact>]
let ``a function has a bounded number of values`` () =
    let parameters = List.init Limits.MaxValues (fun index -> param (100 + index) bv64)
    let entry = block 0 [ param 0 CuToken ] [] (Branch(goto 1 []))
    let wide = block 1 parameters [] (ret [])

    func 0 [] (Single bv64) [ entry; wide ]
    |> rejectsFunction (TooManyValues(Limits.MaxValues + 1))

/// A load whose offset is zero, reached through `length` additions of zero.
let private loadAfter (length: int) : Function =
    let first = Binary(v 100, Alu32, And, use' 1, lit 0UL)

    let chain =
        List.init length (fun index -> Binary(v (101 + index), Alu32, Add, use' (100 + index), lit 0UL))

    straight
        [ ro64; bv32 ]
        (Pair(bv64, ro64))
        (first :: chain @ [ load64 2 3 0 (use' (100 + length)) ])
        (ret [ use' 2; use' 3 ])

[<Fact>]
let ``a range query gives up rather than follow an endless chain`` () =
    acceptsFunction (loadAfter 8)
    rejectsFunction (AccessOutOfBounds 64u) (loadAfter Limits.MaxRangeDepth)

[<Fact>]
let ``a module has a bounded number of instructions`` () =
    let adds = List.init Limits.MaxInstructions (fun index -> Binary(v (100 + index), Alu64, Add, use' 0, lit 1UL))
    let full = straight [ bv64 ] (Single bv64) adds (ret [ use' 0 ])

    let functions =
        List.init (Limits.MaxFullFunctions + 1) (fun index ->
            { full with
                Id = FunctionId index
                Name = $"f{index}" })

    rejects (TooManyInstructions(functions.Length * Limits.MaxInstructions)) (moduleOf functions)
    accepts (moduleOf functions.Tail)

// ---- Alignment ----

let private takesAlignedTo (align: uint32) : Function =
    straight [ Region(regionOf 64u align ReadWrite) ] (Single(Region(regionOf 64u align ReadWrite))) [] (ret [ use' 0 ])

[<Theory>]
[<InlineData(0u)>]
[<InlineData(3u)>]
[<InlineData(32u)>]
[<InlineData(0x8000_0000u)>]
let ``a signature may not state an impossible alignment`` (align: uint32) =
    rejectsFunction (InvalidAlignment align) (takesAlignedTo align)

[<Theory>]
[<InlineData(1u)>]
[<InlineData(8u)>]
[<InlineData(16u)>]
let ``a signature may state a power of two up to the frame's`` (align: uint32) = acceptsFunction (takesAlignedTo align)

// ---- Module names ----

let private named (name: string) : Module =
    { moduleOf [ identity ] with Name = name }

/// The backends name their output files after the module.
[<Theory>]
[<InlineData("../escaped")>]
[<InlineData("../../escaped")>]
[<InlineData("/tmp/escaped")>]
[<InlineData("nested/escaped")>]
[<InlineData("nested\\escaped")>]
[<InlineData(".")>]
[<InlineData("..")>]
[<InlineData("")>]
[<InlineData("9lives")>]
[<InlineData("two words")>]
let ``a module name that could leave a directory is refused`` (name: string) =
    rejects (InvalidModuleName name) (named name)

[<Fact>]
let ``a module name has a longest length`` () =
    accepts (named (String.replicate Limits.MaxModuleNameLength "a"))
    let tooLong = String.replicate (Limits.MaxModuleNameLength + 1) "a"
    rejects (InvalidModuleName tooLong) (named tooLong)
