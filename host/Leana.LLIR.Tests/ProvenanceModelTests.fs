/// Random loops that move regions around, checked against an executor that only tracks where each
/// region really is. The validator may refuse a join that would have been fine. It may never accept
/// one that some input makes wrong.
module Leana.LLIR.Tests.ProvenanceModelTests

open System
open Leana.LLIR
open Leana.LLIR.Tests.Fixtures
open Xunit

[<Literal>]
let private Programs = 3000

[<Literal>]
let private Passes = 3

/// Four pieces of eight bytes, then two empty ones at offsets 0 and 8.
let private lengths = [ 8u; 8u; 8u; 8u; 0u; 0u ]

let private offsets = [ 0u; 8u; 16u; 24u; 0u; 8u ]

let private piece length : ValueType = Region(regionOf length 8u ReadWrite)

/// What an edge hands over: piece `k` of the target is piece `order[k]` of the source.
type private Order = int list

/// What one arm of the branch in the loop does before it passes the pieces on.
type private Arm =
    { /// Two pieces sent through a helper, and whether the helper trades their places.
      Call: (int * int * bool) option
      Order: Order }

type private Shape =
    { Then: Arm
      Else: Arm
      Back: Order
      Exit: Order
      Joined: int * int }

// ---- The executor ----

let private pass (order: Order) (places: uint32 list) : uint32 list = order |> List.map (fun k -> places[k])

let private through (arm: Arm) (places: uint32 list) : uint32 list =
    let called =
        match arm.Call with
        | Some(first, second, true) ->
            places |> List.updateAt first places[second] |> List.updateAt second places[first]
        | Some(_, _, false)
        | None -> places

    pass arm.Order called

/// Whether the join is right when the loop takes the first arm in pass number `chosen` only.
let private adjacentWhen (shape: Shape) (chosen: int) : bool =
    let rec loop (number: int) places =
        let arm = if number = chosen then shape.Then else shape.Else
        let places = through arm places

        if number + 1 < Passes then
            loop (number + 1) (pass shape.Back places)
        else
            pass shape.Exit places

    let places = loop 0 offsets
    let low, high = shape.Joined
    places[high] = places[low] + lengths[low]

// ---- The program ----

let private identity: Order = [ 0..5 ]

/// Values of block `number` start at `number * 100`: the counter, the input, the six pieces, the
/// CuToken, and then whatever the block makes.
let private counter number = number * 100
let private input number = number * 100 + 1
let private pieceAt number k = number * 100 + 2 + k
let private token number = number * 100 + 8

let private parameters number =
    [ param (counter number) bv64; param (input number) bv64 ]
    @ List.mapi (fun k length -> param (pieceAt number k) (piece length)) lengths
    @ [ param (token number) CuToken ]

let private hand number target (order: Order) (names: int list) (cu: int) : Edge =
    let pieces = order |> List.map (fun k -> use' names[k])
    goto target (use' (counter number) :: use' (input number) :: pieces @ [ use' cu ])

let private armBlock number (arm: Arm) : Block =
    let held = List.init lengths.Length (pieceAt number)

    let code, names, cu =
        match arm.Call with
        | None -> [], held, token number
        | Some(first, second, trades) ->
            let results = [ number * 100 + 20; number * 100 + 21 ]
            let returned = number * 100 + 22

            let call =
                CallDirect
                    { Results = List.map v results
                      Callee = FunctionId(if trades then 1 else 2)
                      Arguments = [ use' held[first]; use' held[second] ]
                      Cu = cuFrom (token number) returned }

            [ call ], held |> List.updateAt first results[0] |> List.updateAt second results[1], returned

    block number (parameters number) code (Branch(hand number 4 arm.Order names cu))

let private helper id (order: Order) : Function =
    let types = [ piece 8u; piece 8u ]
    let returned = order |> List.map use'

    { straight types (Pair(piece 8u, piece 8u)) [] (ret returned) with
        Id = FunctionId id
        Name = $"f{id}" }

let private moduleFor (shape: Shape) : Module =
    let cuts =
        [ split 10 11 1 0u
          split 12 13 11 8u
          split 14 15 13 0u
          split 16 17 15 8u
          split 18 19 17 8u ]

    let entry =
        block 0 [ param 0 bv64; param 1 (piece 32u); param 2 CuToken ] cuts
        <| Branch(goto 1 ([ lit 0UL; use' 0 ] @ List.map use' [ 12; 16; 18; 19; 10; 14 ] @ [ use' 2 ]))

    let straightOn number = List.init lengths.Length (pieceAt number)

    let header =
        let test = when64 Eq (use' (counter 1)) (use' (input 1))
        let onwards target = hand 1 target identity (straightOn 1) (token 1)
        block 1 (parameters 1) [] (BranchIf(test, onwards 2, onwards 3))

    let latch =
        let next = 450
        let exit = shape.Exit |> List.map (fun k -> use' (pieceAt 4 k))

        let again =
            hand 4 1 shape.Back (straightOn 4) (token 4)
            |> fun edge -> { edge with Arguments = List.updateAt 0 (use' next) edge.Arguments }

        block 4 (parameters 4) [ Binary(v next, Alu64, Add, use' (counter 1), lit 1UL) ]
        <| BranchLoopBack
            { MaxTrips = uint32 Passes
              Condition = when64 ULt (use' next) (lit (uint64 Passes))
              Header = again
              Exit = goto 5 (exit @ [ use' (token 4) ]) }

    let final =
        let low, high = shape.Joined
        let pieces = List.mapi (fun k length -> param (pieceAt 5 k) (piece length)) lengths
        let joined = [ join 550 (pieceAt 5 low) (pieceAt 5 high) ]
        block 5 (pieces @ [ param (token 5) CuToken ]) joined (TrapAbort 0u)

    let blocks = [ entry; header; armBlock 2 shape.Then; armBlock 3 shape.Else; latch; final ]

    moduleOf
        [ func 0 [ bv64; piece 32u ] (Single bv64) blocks
          helper 1 [ 1; 0 ]
          helper 2 [ 0; 1 ] ]

// ---- Random shapes ----

/// Mostly leaves the pieces alone, and else swaps two of the same length.
let private order (random: Random) : Order =
    let swap first second =
        identity |> List.updateAt first second |> List.updateAt second first

    match random.Next 10 with
    | 0 ->
        let first = random.Next 4
        swap first ((first + 1 + random.Next 3) % 4)
    | 1 -> swap 4 5
    | _ -> identity

let private arm (random: Random) : Arm =
    let call () =
        let first = random.Next 4
        first, (first + 1 + random.Next 3) % 4, random.Next 3 = 0

    { Call = if random.Next 3 = 0 then Some(call ()) else None
      Order = order random }

/// Pairs that are neighbours if nothing moves, and a few that are not.
let private joins =
    [ 0, 1
      1, 2
      2, 3
      4, 0
      0, 5
      5, 1
      1, 0
      0, 2
      4, 5 ]

let private generate (seed: int) : Shape =
    let random = Random seed

    { Then = arm random
      Else = arm random
      Back = order random
      Exit = order random
      Joined = joins[random.Next joins.Length] }

/// One number per pass, and one that never matches.
let private inputs = [ 0..Passes ]

let private accepted (seed: int) (shape: Shape) : bool =
    match Planner.plan (moduleFor shape) |> Result.bind Validator.validate with
    | Ok _ -> true
    | Error { Violation = JoinNotAdjacent _ } -> false
    | Error error -> failwith $"seed {seed}: {error}"

[<Fact>]
let ``no accepted join is wrong for any input`` () =
    let verdicts =
        List.init Programs (fun seed ->
            let shape = generate seed
            let right = inputs |> List.forall (adjacentWhen shape)
            let verdict = accepted seed shape
            Assert.True(right || not verdict, $"seed {seed} was accepted but is wrong: {shape}")
            shape, verdict, right)

    let count condition = verdicts |> List.filter condition |> List.length
    let moves (shape: Shape) = shape.Back <> identity || shape.Exit <> identity || shape.Then.Call.IsSome

    // Each kind must come up often enough to mean something.
    Assert.InRange(count (fun (_, verdict, _) -> verdict), 600, Programs)
    Assert.InRange(count (fun (shape, verdict, _) -> verdict && moves shape), 200, Programs)
    Assert.InRange(count (fun (_, _, right) -> not right), 600, Programs)
    // Refusing a right program is allowed, but a validator that refused most would be useless.
    Assert.InRange(count (fun (_, verdict, right) -> right && not verdict), 0, Programs / 5)
