/// The shared helpers both backends rely on: worst-case cost, parallel moves, register allocation.
module Leana.LLIR.Tests.AnalysisTests

open Leana.LLIR
open Leana.LLIR.Tests.Fixtures
open Xunit

let private costOf (order: string list) (forward: Map<string, string list>) (costs: Map<string, uint64>) loops =
    WorstCase.cost
        { Order = order
          Forward = fun node -> forward.TryFind node |> Option.defaultValue []
          Cost = fun node -> costs[node]
          Loops = loops }

[<Fact>]
let ``a merge takes the dearer arm`` () =
    let forward = Map.ofList [ "a", [ "b"; "c" ]; "b", [ "d" ]; "c", [ "d" ] ]
    let costs = Map.ofList [ "a", 1UL; "b", 10UL; "c", 3UL; "d", 5UL ]
    Assert.Equal(16UL, costOf [ "a"; "b"; "c"; "d" ] forward costs [])

[<Fact>]
let ``nested loops multiply`` () =
    let forward = Map.ofList [ "e", [ "o" ]; "o", [ "i" ]; "i", [ "j" ]; "j", [ "l" ]; "l", [ "x" ] ]
    let costs = Map.ofList [ "e", 1UL; "o", 1UL; "i", 1UL; "j", 1UL; "l", 1UL; "x", 1UL ]

    let loops =
        [ { Header = "o"; Latch = "l"; MaxTrips = 5UL }
          { Header = "i"; Latch = "j"; MaxTrips = 3UL } ]

    // Inner: 3 * 2 + 1 = 7. Outer: 5 * (1 + 7 + 1) + 1 = 46. Entry and exit add 2.
    Assert.Equal(48UL, costOf [ "e"; "o"; "i"; "j"; "l"; "x" ] forward costs loops)

[<Fact>]
let ``a cost that overflows saturates instead of wrapping`` () =
    let loops = [ { Header = "a"; Latch = "a"; MaxTrips = System.UInt64.MaxValue } ]
    Assert.Equal(System.UInt64.MaxValue, costOf [ "a" ] Map.empty (Map.ofList [ "a", 3UL ]) loops)

let private runMoves (moves: (int * int) list) (start: Map<int, int>) : Map<int, int> =
    moves |> List.fold (fun state (destination, source) -> Map.add destination state[source] state) start

[<Fact>]
let ``parallel moves match simultaneous assignment for every mapping of four places`` () =
    let places = [ 0..3 ]
    let temporary = 99
    let start = places |> List.map (fun place -> place, place * 10) |> Map.ofList

    let mappings =
        [ for a in places do
              for b in places do
                  for c in places do
                      for d in places -> List.zip places [ a; b; c; d ] ]

    for moves in mappings do
        let finished = runMoves (ParallelMove.sequence temporary moves) start

        for destination, source in moves do
            Assert.Equal(source * 10, finished[destination])

let private factsOf (target: Function) : FunctionFacts =
    match Validator.validate (moduleOf [ target ]) with
    | Ok validated -> validated.Facts target.Id
    | Error error -> failwith $"{error}"

/// `count` sums that all stay live until the end.
let private pressure count : Function =
    let sums = List.init count (fun i -> Binary(v (100 + i), Alu64, Add, use' 0, lit (uint64 i)))

    let folds =
        List.init count (fun i ->
            let before = if i = 0 then use' 0 else use' (200 + i - 1)
            Binary(v (200 + i), Alu64, Xor, before, use' (100 + i)))

    straight [ bv64 ] (Single bv64) (sums @ folds) (ret [ use' (200 + count - 1) ])

[<Fact>]
let ``values live at once never share a home`` () =
    let count = 12
    let file = { Volatile = [ "a"; "b" ]; Preserved = [ "c"; "d" ] }
    let allocation = Allocation.allocate file (fun _ -> false) (factsOf (pressure count))
    let together = List.init count (fun i -> allocation.Homes[v (100 + i)])
    Assert.Equal(count, together |> List.distinct |> List.length)
    Assert.True(allocation.SpillCells >= count - 4)

[<Fact>]
let ``a value live across a clobber never sits in a volatile register`` () =
    let compute = Binary(v 1, Alu64, Add, use' 0, lit 1UL)
    let clobber = Binary(v 2, Alu64, Mul, use' 0, lit 3UL)
    let finish = Binary(v 3, Alu64, Add, use' 1, use' 2)
    let target = straight [ bv64 ] (Single bv64) [ compute; clobber; finish ] (ret [ use' 3 ])
    let file = { Volatile = [ "volatile" ]; Preserved = [] }
    let allocation = Allocation.allocate file (fun item -> item = clobber) (factsOf target)
    Assert.Equal(Spilled 0, allocation.Homes[v 1])

[<Fact>]
let ``slots are laid out below the spill area without overlap`` () =
    let slots = [ slot 0 1u 1u; slot 1 32u 16u; slot 2 8u 8u ]
    let depths = FrameLayout.slotDepths { Slots = slots; SpillBytes = 16u; FrameBytes = 64u }
    Assert.Equal<Map<SlotId, uint32>>(Map.ofList [ SlotId 1, 48u; SlotId 2, 56u; SlotId 0, 57u ], depths)

[<Fact>]
let ``syscall bits are distinct and cover the assigned mask`` () =
    Assert.Equal<int list>([ 0..17 ], Syscalls.all |> List.map Syscalls.bit)
    Assert.Equal(0x3FFFFUL, Syscalls.assignedMask)
