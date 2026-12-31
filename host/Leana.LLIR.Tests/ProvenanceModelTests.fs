/// Random loops that move regions around, checked against an executor that only tracks where each
/// region really is. The validator may refuse a join that would have been fine. It may never accept
/// one that some input makes wrong.
module Leana.LLIR.Tests.ProvenanceModelTests

open System
open Leana.LLIR
open Leana.LLIR.Tests.Fixtures
open Xunit

[<Literal>]
let private Programs = 4000

[<Literal>]
let private Passes = 3

/// Four pieces of eight bytes, then two empty ones at offsets 0 and 8.
let private lengths = [ 8u; 8u; 8u; 8u; 0u; 0u ]

let private offsets = [ 0u; 8u; 16u; 24u; 0u; 8u ]

let private piece length : ValueType = Region(regionOf length 8u ReadWrite)
/// The two halves of a piece; the upper one is less aligned.
let private lower: ValueType = Region(regionOf 4u 8u ReadWrite)
let private upper: ValueType = Region(regionOf 4u 4u ReadWrite)

/// What an edge hands over: piece `k` of the target is piece `order[k]` of the source.
type private Order = int list

/// What a helper does with the places of the two pieces it is given.
type private Trade =
    | Keeps
    | Trades
    /// Trades them in the first pass only, and returns from a block of its own either way.
    | TradesAtFirst

/// What one arm of the branch in the loop does before it passes the pieces on.
type private Arm =
    { /// Two pieces sent through a helper, and what the helper does with them.
      Call: (int * int * Trade) option
      Order: Order }

/// What happens after the loop. Pieces are named 0 to 5, the two results of the helper 6 and 7,
/// and the results of the joins 8 and 9.
type private Ending =
    { /// The piece a helper cuts in two, and whether it returns the upper half first.
      Halve: (int * bool) option
      Joins: (int * int) list }

type private Shape =
    { Then: Arm
      Else: Arm
      Back: Order
      Exit: Order
      Ending: Ending }

// ---- The executor ----

/// Where a named region starts and how long it is.
type private Spans = Map<int, struct (uint32 * uint32)>

let private spansOf (places: uint32 list) : Spans =
    List.zip places lengths
    |> List.mapi (fun name (start, length) -> name, struct (start, length))
    |> Map.ofList

let private halve (ending: Ending) (spans: Spans) : Spans =
    match ending.Halve with
    | None -> spans
    | Some(name, upperFirst) ->
        let struct (start, _) = spans[name]
        let first, second = if upperFirst then start + 4u, start else start, start + 4u
        spans.Remove(name).Add(6, struct (first, 4u)).Add(7, struct (second, 4u))

/// Whether every join of the ending is one of neighbours.
let private joinsRight (ending: Ending) (places: uint32 list) : bool =
    let join (right, spans: Spans, name) (low, high) =
        let struct (start, length) = spans[low]
        let struct (next, rest) = spans[high]
        right && next = start + length, spans.Add(name, struct (start, length + rest)), name + 1

    let right, _, _ = ending.Joins |> List.fold join (true, halve ending (spansOf places), 8)
    right

let private pass (order: Order) (places: uint32 list) : uint32 list = order |> List.map (fun k -> places[k])

let private through (number: int) (arm: Arm) (places: uint32 list) : uint32 list =
    let swapped first second =
        places |> List.updateAt first places[second] |> List.updateAt second places[first]

    let called =
        match arm.Call with
        | Some(first, second, Trades) -> swapped first second
        | Some(first, second, TradesAtFirst) -> if number = 0 then swapped first second else places
        | Some(_, _, Keeps)
        | None -> places

    pass arm.Order called

/// Whether the ending is right when the loop takes the first arm in pass number `chosen` only.
let private rightWhen (shape: Shape) (chosen: int) : bool =
    let rec loop (number: int) places =
        let arm = if number = chosen then shape.Then else shape.Else
        let places = through number arm places

        if number + 1 < Passes then
            loop (number + 1) (pass shape.Back places)
        else
            pass shape.Exit places

    joinsRight shape.Ending (loop 0 offsets)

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

let private call callee (results: int list) (arguments: Operand list) (taken, returned) : Instruction =
    CallDirect
        { Results = List.map v results
          Callee = FunctionId callee
          Arguments = arguments
          Cu = cuFrom taken returned }

let private armBlock number (arm: Arm) : Block =
    let held = List.init lengths.Length (pieceAt number)

    let code, names, cu =
        match arm.Call with
        | None -> [], held, token number
        | Some(first, second, trade) ->
            let results = [ number * 100 + 20; number * 100 + 21 ]
            let returned = number * 100 + 22
            let pieces = [ use' held[first]; use' held[second] ]

            let callee, arguments =
                match trade with
                | Trades -> 1, pieces
                | Keeps -> 2, pieces
                | TradesAtFirst -> 5, pieces @ [ use' (counter number) ]

            let made = call callee results arguments (token number, returned)
            [ made ], held |> List.updateAt first results[0] |> List.updateAt second results[1], returned

    block number (parameters number) code (Branch(hand number 4 arm.Order names cu))

let private helper id (parameters: ValueType list) returns code results : Function =
    { straight parameters returns code (ret (List.map use' results)) with
        Id = FunctionId id
        Name = $"f{id}" }

/// Trades its pieces if its number is zero, and returns from each path on its own.
let private tradesAtFirst: Function =
    let both = [ piece 8u; piece 8u ]
    let held first = [ param first (piece 8u); param (first + 1) (piece 8u); param (first + 2) CuToken ]
    let arguments = [ use' 0; use' 1; use' 9 ]
    let fork = BranchIf(when64 Eq (use' 2) (lit 0UL), goto 1 arguments, goto 2 arguments)

    { func
          5
          (both @ [ bv64 ])
          (Pair(piece 8u, piece 8u))
          [ block 0 [ param 0 (piece 8u); param 1 (piece 8u); param 2 bv64; param 9 CuToken ] [] fork
            block 1 (held 3) [] (Return([ use' 4; use' 3 ], v 5))
            block 2 (held 6) [] (Return([ use' 6; use' 7 ], v 8)) ] with
        Name = "f5" }

/// Trading and keeping two pieces, and cutting one in two with either half first.
let private helpers: Function list =
    let both = [ piece 8u; piece 8u ]
    let cut = [ split 1 2 0 4u ]

    [ helper 1 both (Pair(piece 8u, piece 8u)) [] [ 1; 0 ]
      helper 2 both (Pair(piece 8u, piece 8u)) [] [ 0; 1 ]
      helper 3 [ piece 8u ] (Pair(lower, upper)) cut [ 1; 2 ]
      helper 4 [ piece 8u ] (Pair(upper, lower)) cut [ 2; 1 ]
      tradesAtFirst ]

let private entry: Block =
    let cuts =
        [ split 10 11 1 0u
          split 12 13 11 8u
          split 14 15 13 0u
          split 16 17 15 8u
          split 18 19 17 8u ]

    block 0 [ param 0 bv64; param 1 (piece 32u); param 2 CuToken ] cuts
    <| Branch(goto 1 ([ lit 0UL; use' 0 ] @ List.map use' [ 12; 16; 18; 19; 10; 14 ] @ [ use' 2 ]))

let private header: Block =
    let held = List.init lengths.Length (pieceAt 1)
    let test = when64 Eq (use' (counter 1)) (use' (input 1))
    let onwards target = hand 1 target identity held (token 1)
    block 1 (parameters 1) [] (BranchIf(test, onwards 2, onwards 3))

let private latch (shape: Shape) : Block =
    let next = 450
    let held = List.init lengths.Length (pieceAt 4)
    let exit = shape.Exit |> List.map (fun k -> use' held[k])
    let back = hand 4 1 shape.Back held (token 4)

    block 4 (parameters 4) [ Binary(v next, Alu64, Add, use' (counter 1), lit 1UL) ]
    <| BranchLoopBack
        { MaxTrips = uint32 Passes
          Condition = when64 ULt (use' next) (lit (uint64 Passes))
          Header = { back with Arguments = List.updateAt 0 (use' next) back.Arguments }
          Exit = goto 5 (exit @ [ use' (token 4) ]) }

/// The value that holds the region of this name in the final block.
let private valueOf (name: int) : int =
    if name < 6 then pieceAt 5 name
    elif name < 8 then 514 + name
    else 542 + name

let private final (ending: Ending) : Block =
    let pieces = List.mapi (fun k length -> param (pieceAt 5 k) (piece length)) lengths

    let cut =
        match ending.Halve with
        | None -> []
        | Some(name, upperFirst) ->
            let callee = if upperFirst then 4 else 3
            [ call callee [ valueOf 6; valueOf 7 ] [ use' (valueOf name) ] (token 5, 530) ]

    let joins =
        ending.Joins |> List.mapi (fun index (low, high) -> join (valueOf (8 + index)) (valueOf low) (valueOf high))

    block 5 (pieces @ [ param (token 5) CuToken ]) (cut @ joins) (TrapAbort 0u)

let private moduleFor (shape: Shape) : Module =
    let blocks =
        [ entry; header; armBlock 2 shape.Then; armBlock 3 shape.Else; latch shape; final shape.Ending ]

    moduleOf (func 0 [ bv64; piece 32u ] (Single bv64) blocks :: helpers)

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
        let trade = [ Keeps; Keeps; Trades; TradesAtFirst ][random.Next 4]
        first, (first + 1 + random.Next 3) % 4, trade

    { Call = if random.Next 3 = 0 then Some(call ()) else None
      Order = order random }

/// Mostly two regions that are neighbours if nothing moves, else any two. After a cut, also the
/// pieces that would be neighbours of a half if its offset were forgotten.
let private joinOf (random: Random) (halve: (int * bool) option) (spans: Spans) : int * int =
    let names = spans |> Map.keys |> List.ofSeq

    let pairs =
        List.allPairs names names |> List.filter (fun (low, high) -> low <> high)

    let adjacent =
        pairs
        |> List.filter (fun (low, high) ->
            let struct (start, length) = spans[low]
            let struct (next, _) = spans[high]
            next = start + length)

    let forgetful =
        match halve with
        | Some(name, _) when name > 0 && name < 4 -> [ name - 1, 6; name - 1, 7 ]
        | Some _
        | None -> []
        |> List.filter (fun (low, high) -> spans.ContainsKey low && spans.ContainsKey high)

    match random.Next 10, adjacent, forgetful with
    | (0 | 1), _, _ :: _ -> forgetful[random.Next forgetful.Length]
    | 2, _, _ -> pairs[random.Next pairs.Length]
    | _, _ :: _, _ -> adjacent[random.Next adjacent.Length]
    | _, [], _ -> pairs[random.Next pairs.Length]

let private ending (random: Random) : Ending =
    let cut =
        if random.Next 3 = 0 then
            Some(random.Next 4, random.Next 3 = 0)
        else
            None

    let add (joins, spans: Spans, name) _ =
        let low, high = joinOf random cut spans
        let struct (start, length) = spans[low]
        let struct (_, rest) = spans[high]
        let joined = spans.Remove(low).Remove(high).Add(name, struct (start, length + rest))
        joins @ [ low, high ], joined, name + 1

    let start = halve { Halve = cut; Joins = [] } (spansOf offsets)
    let joins, _, _ = [ 1 .. 1 + random.Next 2 ] |> List.fold add ([], start, 8)
    { Halve = cut; Joins = joins }

let private generate (seed: int) : Shape =
    let random = Random seed

    { Then = arm random
      Else = arm random
      Back = order random
      Exit = order random
      Ending = ending random }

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
            let right = inputs |> List.forall (rightWhen shape)
            let verdict = accepted seed shape
            Assert.True(right || not verdict, $"seed {seed} was accepted but is wrong: {shape}")
            shape, verdict, right)

    let count condition = verdicts |> List.filter condition |> List.length
    let moves (shape: Shape) = shape.Back <> identity || shape.Exit <> identity || shape.Then.Call.IsSome

    // Each kind must come up often enough to mean something.
    Assert.InRange(count (fun (_, verdict, _) -> verdict), 600, Programs)
    Assert.InRange(count (fun (shape, verdict, _) -> verdict && moves shape), 200, Programs)
    Assert.InRange(count (fun (shape, verdict, _) -> verdict && shape.Ending.Halve.IsSome), 100, Programs)
    Assert.InRange(count (fun (shape, verdict, _) -> verdict && shape.Ending.Joins.Length = 2), 200, Programs)
    Assert.InRange(count (fun (_, _, right) -> not right), 600, Programs)
    // Refusing a right program is allowed, but a validator that refused most would be useless.
    Assert.InRange(count (fun (_, verdict, right) -> right && not verdict), 0, Programs / 5)
