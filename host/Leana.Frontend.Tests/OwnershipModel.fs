/// Random programs that split, join, change, swap and hand around the pieces of one region.
///
/// The model says which of them must be refused, and what the others do to memory. It works on the
/// steps below and shares no code with the frontend, the validator or a backend.
module Leana.Frontend.Tests.OwnershipModel

type Step =
    /// `Low` gets the first `At` bytes.
    | Split of source: int * at: int * low: int * high: int
    | Join of low: int * high: int * joined: int
    | Store of source: int * offset: int * value: byte * result: int
    /// Calls the helper `touch` for the length of `source`.
    | Touch of source: int * value: byte * result: int
    /// Tests one bit of the scalar. The results of the arm that runs get the names in `results`.
    | Choose of bit: int * whenSet: Arm * whenClear: Arm * results: int list

and Arm = { Steps: Step list; Results: int list }

type Verdict =
    | Accepted
    /// Some path joins pieces that are not neighbours, or paths disagree on where a piece lies.
    | NotNeighbours
    | UsedTwice
    | Unused

type Program =
    { Steps: Step list
      Result: int
      Lengths: Map<int, int>
      Verdict: Verdict }

/// The bytes of the region every program starts with, as piece 0.
[<Literal>]
let RegionBytes = 64

// ---- What must be refused ----

/// Pieces of one `Root` lie `Start` bytes from it. Nothing relates different roots.
[<Struct>]
type private Place = { Root: int; Start: int }

type private Model =
    { Places: Map<int, Place>
      Lengths: Map<int, int>
      /// Names not used yet, latest first.
      Alive: int list
      /// Names in scope that are used up.
      Used: int list
      Next: int
      Verdict: Verdict }

let private neighbours (model: Model) low high : bool =
    let first, second = model.Places[low], model.Places[high]
    first.Root = second.Root && first.Start + model.Lengths[low] = second.Start

let private useUp (model: Model) name : Model =
    if List.contains name model.Alive then
        { model with
            Alive = List.except [ name ] model.Alive
            Used = name :: model.Used }
    else
        { model with Verdict = UsedTwice }

let private define (model: Model) length place : int * Model =
    model.Next,
    { model with
        Places = model.Places.Add(model.Next, place)
        Lengths = model.Lengths.Add(model.Next, length)
        Alive = model.Next :: model.Alive
        Next = model.Next + 1 }

/// A region about whose place nothing is known. Names are never reused, so its own is a new root.
let private unknownPlace (model: Model) : Place = { Root = model.Next; Start = 0 }

// ---- Generation ----

let private chance (random: System.Random) percent : bool = random.Next 100 < percent
let private pick (random: System.Random) (items: 'T list) : 'T = items[random.Next items.Length]

/// Now and then a name that is already used up.
let private pickName (random: System.Random) (model: Model) : int =
    if not model.Used.IsEmpty && chance random 1 then
        pick random model.Used
    else
        pick random model.Alive

let private split (random: System.Random) model : Step * Model =
    let source = pickName random model
    let length, place = model.Lengths[source], model.Places[source]
    // Half the splits are in the middle, so that there are equal lengths to swap.
    let at = if chance random 50 then length / 2 else random.Next(length + 1)
    let low, model = define (useUp model source) at place
    let high, model = define model (length - at) { place with Start = place.Start + at }
    Split(source, at, low, high), model

let private join (model: Model) low high : Step * Model =
    let verdict = if neighbours model low high then model.Verdict else NotNeighbours
    let model = useUp (useUp { model with Verdict = verdict } low) high
    let joined, model = define model (model.Lengths[low] + model.Lengths[high]) model.Places[low]
    Join(low, high, joined), model

let private neighbourPairs (model: Model) : (int * int) list =
    List.allPairs model.Alive model.Alive
    |> List.filter (fun (low, high) -> low <> high && neighbours model low high)

let private change (random: System.Random) model : Step * Model =
    let source = pickName random model
    let length, place = model.Lengths[source], model.Places[source]
    let value = byte (random.Next 256)
    let result, model = define (useUp model source) length place

    if length > 0 && chance random 50 then
        Store(source, random.Next length, value, result), model
    else
        Touch(source, value, result), model

/// Joins whatever is left into one piece, whether that is right or not.
let rec private joinAll steps (model: Model) : Step list * Model =
    match model.Alive, neighbourPairs model with
    | [ _ ], _ -> steps, model
    | _, (low, high) :: _
    | high :: low :: _, [] ->
        let step, model = join model low high
        joinAll (step :: steps) model
    | [], [] -> failwith "every step leaves at least one piece"

let rec private steps (random: System.Random) depth count done' (model: Model) : Step list * Model =
    if count = 0 || model.Verdict = UsedTwice then
        done', model
    else
        let step, model = step random depth model
        steps random depth (count - 1) (step :: done') model

and private step (random: System.Random) depth model : Step * Model =
    match random.Next 10, neighbourPairs model with
    | (0 | 1 | 2), _ -> split random model
    | (3 | 4), (_ :: _ as pairs) -> pick random pairs ||> join model
    | (5 | 6 | 7), _ when depth > 0 -> choose random depth model
    | _ -> change random model

/// Hands one or two pieces to the arms of an `if`, which hand back as many of the same lengths.
and private choose (random: System.Random) depth model : Step * Model =
    let first = pick random model.Alive

    let sources =
        match List.except [ first ] model.Alive with
        | [] -> [ first ]
        | others -> if chance random 70 then [ first; pick random others ] else [ first ]

    let bit = random.Next 8
    let whenSet, afterSet = arm random (depth - 1) sources model
    let whenClear, afterClear = arm random (depth - 1) sources { afterSet with Used = model.Used }

    // Nothing is defined after an arm that uses a name twice, but the program must still be complete.
    let meet (names, model) (source, set, clear) =
        let agreed = afterSet.Places[set] = afterClear.Places[clear]
        let place = if agreed then afterSet.Places[set] else unknownPlace model
        let name, model = define model model.Lengths[source] place
        name :: names, model

    let kept =
        { afterClear with
            Alive = List.except sources model.Alive
            Used = sources @ model.Used }

    let names, model = List.zip3 sources whenSet.Results whenClear.Results |> List.fold meet ([], kept)
    Choose(bit, whenSet, whenClear, List.rev names), model

/// Works on each of `sources` alone and puts it together again. Two of one length may trade places.
and private arm (random: System.Random) depth sources (model: Model) : Arm * Model =
    let work (done', results, model: Model) source =
        if model.Verdict = UsedTwice then
            done', source :: results, model
        else
            let done', model = steps random depth (random.Next 4) done' { model with Alive = [ source ] }

            if model.Verdict = UsedTwice then
                done', source :: results, model
            else
                let done', model = joinAll done' model
                done', model.Alive.Head :: results, model

    let done', results, model = List.fold work ([], [], model) sources
    let inOrder = List.rev results

    let swaps =
        match sources with
        | [ first; second ] -> model.Lengths[first] = model.Lengths[second] && chance random 20
        | _ -> false

    { Steps = List.rev done'
      Results = if swaps then results else inOrder },
    model

/// Leaves an empty piece from the end unused.
let private cutOffEmptyPiece steps (model: Model) : Step list * Model =
    let whole = model.Alive.Head
    let low, model = define (useUp model whole) RegionBytes model.Places[whole]
    let high = model.Next
    Split(whole, RegionBytes, low, high) :: steps, { model with Verdict = Unused }

/// The same seed always gives the same program.
let generate (seed: int) : Program =
    let random = System.Random seed

    let start =
        { Places = Map.ofList [ 0, { Root = 0; Start = 0 } ]
          Lengths = Map.ofList [ 0, RegionBytes ]
          Alive = [ 0 ]
          Used = []
          Next = 1
          Verdict = Accepted }

    let done', model = steps random 3 (4 + random.Next 10) [] start
    let forgets = chance random 5

    let done', model =
        if model.Verdict = UsedTwice then done', model
        elif forgets then joinAll done' model ||> cutOffEmptyPiece
        else joinAll done' model

    { Steps = List.rev done'
      Result = model.Alive |> List.tryHead |> Option.defaultValue 0
      Lengths = model.Lengths
      Verdict = model.Verdict }

// ---- Source text ----

let private touchName length = $"touch{length}"

/// Writes the first byte, and for small values the last one too, on a path of its own.
let private touchSource length : string =
    let signature =
        $"def {touchName length} (@1 r : LinearRegion {length} RW) (x : BitVec 64) : LinearRegion {length} RW :="

    if length = 0 then
        $"{signature} if x == 0 then r else r"
    else
        $"{signature} let r := store_u8 r 0 (trunc8 x); if x < 128 then store_u8 r {length - 1} (trunc8 (x + 1)) else r"

let private pieces (names: int list) : string =
    match names |> List.map (fun name -> $"p{name}") with
    | [ name ] -> name
    | several -> several |> String.concat ", " |> sprintf "(%s)"

let rec private write (lengths: Map<int, int>) (step: Step) : string =
    match step with
    | Split(source, at, low, high) -> $"let (p{low}, p{high}) := split_at p{source} {at};"
    | Join(low, high, joined) -> $"let p{joined} := join p{low} p{high};"
    | Store(source, offset, value, result) -> $"let p{result} := store_u8 p{source} {offset} {value};"
    | Touch(source, value, result) -> $"let p{result} := {touchName lengths[source]} p{source} {value};"
    | Choose(bit, whenSet, whenClear, results) ->
        let arm (arm: Arm) = $"{writeAll lengths arm.Steps} {pieces arm.Results}"
        $"let {pieces results} := if a &&& {1 <<< bit} != 0 then {arm whenSet} else {arm whenClear};"

and private writeAll lengths (steps: Step list) : string = steps |> List.map (write lengths) |> String.concat "\n"

/// Statements that turn the region `p0` into the piece `Result`, depending on the scalar `a`.
let bodyOf (program: Program) : string = writeAll program.Lengths program.Steps

/// The functions that `bodyOf` calls.
let helpersOf (program: Program) : string =
    program.Lengths |> Map.values |> Seq.distinct |> Seq.map touchSource |> String.concat "\n"

// ---- What accepted programs do ----

/// Pieces are intervals of `memory` here: the first byte and the length.
type private Machine =
    { Memory: byte array
      Pieces: Map<int, struct (int * int)> }

let private setByte index value (machine: Machine) : Machine =
    { machine with Memory = Array.updateAt index value machine.Memory }

let private name piece interval (machine: Machine) : Machine =
    { machine with Pieces = machine.Pieces.Add(piece, interval) }

let private touch start length (value: byte) (machine: Machine) : Machine =
    if length = 0 then
        machine
    else
        let machine = setByte start value machine
        if value < 128uy then setByte (start + length - 1) (value + 1uy) machine else machine

let rec private execute (scalar: uint64) (machine: Machine) (step: Step) : Machine =
    match step with
    | Split(source, at, low, high) ->
        let struct (start, length) = machine.Pieces[source]
        machine |> name low (struct (start, at)) |> name high (struct (start + at, length - at))
    | Join(low, high, joined) ->
        let struct (start, length), struct (next, rest) = machine.Pieces[low], machine.Pieces[high]
        if start + length <> next then failwith "the model accepted a join of parts that are not neighbours"
        name joined (struct (start, length + rest)) machine
    | Store(source, offset, value, result) ->
        let struct (start, length) = machine.Pieces[source]
        machine |> setByte (start + offset) value |> name result (struct (start, length))
    | Touch(source, value, result) ->
        let struct (start, length) = machine.Pieces[source]
        machine |> touch start length value |> name result (struct (start, length))
    | Choose(bit, whenSet, whenClear, results) ->
        let arm = if (scalar >>> bit) &&& 1UL = 1UL then whenSet else whenClear
        let machine = List.fold (execute scalar) machine arm.Steps

        List.zip results arm.Results
        |> List.fold (fun machine (result, piece) -> name result machine.Pieces[piece] machine) machine

/// The region after an accepted program.
let run (program: Program) (scalar: uint64) (memory: byte array) : byte array =
    let start =
        { Memory = memory
          Pieces = Map.ofList [ 0, struct (0, RegionBytes) ] }

    (List.fold (execute scalar) start program.Steps).Memory
