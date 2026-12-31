/// Branches, loops, calls, register pressure, stack frames and the ways a program can end
/// (docs/LSEC-QA.md section 5, the last two rows).
module Leana.DiffFuzz.Tests.FlowTests

open System.Threading.Tasks
open Leana.LLIR
open Leana.LLIR.Tests.Fixtures
open Leana.Codegen.SBPF
open Leana.DiffFuzz.Tests.Harness
open Leana.DiffFuzz.Tests.Programs
open Xunit

/// `if p0 comparison right then 1 else 0`, where `right` is p1 or a literal.
let private comparing id width comparison (right: Operand) : Function =
    let body = Body(10, 0, 2)
    let left, right = narrowTo body width (use' 0), narrowTo body width right

    let condition =
        { Width = width
          Comparison = comparison
          Left = left
          Right = right }

    let answer number cu value =
        block number [ param cu CuToken ] [] (Return([ lit value ], v cu))

    internalFunction id [ bv64; bv64 ] []
    <| [ block 0 [ param 0 bv64; param 1 bv64; param 2 CuToken ] body.Instructions
         <| BranchIf(condition, goto 1 [ use' 2 ], goto 2 [ use' 2 ])
         answer 1 3 1UL
         answer 2 4 0UL ]

/// One result word per comparison and right-hand side.
let private comparisonProgram name width (rights: Operand list) : Module * (AluWidth * Comparison * Operand) list =
    let cases = List.allPairs Isa.allComparisons rights |> List.map (fun (comparison, right) -> width, comparison, right)
    let callees = cases |> List.mapi (fun index (width, comparison, right) -> comparing (index + 1) width comparison right)

    computing name 2 cases.Length callees (fun body inputs ->
        cases |> List.mapi (fun index _ -> body.Call(index + 1, inputs))),
    cases

let private comparisonCases cases =
    Reference.edgePairs
    |> List.map (fun (a, b) ->
        let result (width, comparison, right) =
            let right =
                match right with
                | Literal value -> value
                | Value _ -> b

            if Reference.holds width comparison a right then 1UL else 0UL

        computes [ a; b ] (List.map result cases))

[<Fact>]
let ``signed and unsigned comparisons take the same branch`` () : Task =
    task {
        for width in [ Alu32; Alu64 ] do
            let program, cases = comparisonProgram $"compare_{width}" width [ use' 1 ]
            do! agree program (comparisonCases cases)
            let literals, cases = comparisonProgram $"compare_literals_{width}" width (List.map lit Reference.edges)
            do! agree literals (comparisonCases cases)
    }

// ---- Loops ----

/// `for i in 0 .. trips - 1 do sum <- sum * 3 + i`, starting from p0, and leaving early at `i = p1`.
let private summing (trips: uint32) : Function =
    let latch =
        BranchLoopBack
            { MaxTrips = trips
              Condition = when64 ULt (use' 13) (lit (uint64 trips))
              Header = goto 1 [ use' 13; use' 12; use' 14 ]
              Exit = goto 3 [ use' 12; use' 14 ] }

    let body =
        [ Binary(v 11, Alu64, Mul, use' 4, lit 3UL)
          Binary(v 12, Alu64, Add, use' 11, use' 3)
          Binary(v 13, Alu64, Add, use' 3, lit 1UL) ]

    internalFunction 1 [ bv64; bv64 ] []
    <| [ block 0 [ param 0 bv64; param 1 bv64; param 2 CuToken ] [] (Branch(goto 1 [ lit 0UL; use' 0; use' 2 ]))
         block 1 [ param 3 bv64; param 4 bv64; param 5 CuToken ] []
         <| BranchIf(when64 Eq (use' 3) (use' 1), goto 3 [ use' 4; use' 5 ], goto 2 [ use' 5 ])
         block 2 [ param 14 CuToken ] body latch
         block 3 [ param 15 bv64; param 16 CuToken ] [] (Return([ use' 15 ], v 16)) ]

let private sum (trips: uint32) (start: uint64) (stop: uint64) : uint64 =
    Seq.init (int trips) uint64
    |> Seq.takeWhile (fun index -> index <> stop)
    |> Seq.fold (fun total index -> total * 3UL + index) start

[<Theory>]
[<InlineData(1u)>]
[<InlineData(2u)>]
[<InlineData(1000u)>]
let ``bounded loops run the same number of times`` (trips: uint32) : Task =
    task {
        let program = computing $"loop_{trips}" 2 1 [ summing trips ] (fun body inputs -> [ body.Call(1, inputs) ])
        let last = uint64 trips - 1UL

        do!
            List.allPairs [ 0UL; 1UL; System.UInt64.MaxValue ] [ 0UL; 1UL; last; last + 1UL; 5000UL ]
            |> List.map (fun (start, stop) -> computes [ start; stop ] [ sum trips start stop ])
            |> agree program
    }

// ---- Calls and register pressure ----

/// `f_i(x) = x' - f_(i+1)(x')` with `x' = 3x + i`, so every frame holds a value across its call.
let private link (id: int) (last: int) : Function =
    leaf id 1 (fun body parameters ->
        let tripled = body.Define(fun result -> Binary(result, Alu64, Mul, parameters[0], lit 3UL))
        let mine = body.Define(fun result -> Binary(result, Alu64, Add, tripled, lit (uint64 id)))

        if id = last then
            mine
        else
            let below = body.Call(id + 1, [ mine ])
            body.Define(fun result -> Binary(result, Alu64, Sub, mine, below)))

let rec private chain (id: int) (last: int) (x: uint64) : uint64 =
    let mine = x * 3UL + uint64 id
    if id = last then mine else mine - chain (id + 1) last mine

[<Theory>]
[<InlineData(2)>]
[<InlineData(3)>]
[<InlineData(32)>]
[<InlineData(64)>]
let ``nested calls keep their callers' values`` (depth: int) : Task =
    task {
        let last = depth - 1
        let callees = List.init last (fun index -> link (index + 1) last)
        let program = computing $"depth_{depth}" 1 1 callees (fun body inputs -> [ body.Call(1, inputs) ])
        do! Reference.edges |> List.map (fun a -> computes [ a ] [ chain 1 last a ]) |> agree program
    }

let private factors = [ 3UL..16UL ]

/// Fourteen products and five parameters, all still needed after a call.
let private pressure: Function =
    leaf 1 5 (fun body parameters ->
        let product index factor =
            body.Define(fun result -> Binary(result, Alu64, Mul, parameters[index % 5], lit factor))

        let products = factors |> List.mapi product
        let called = body.Call(2, List.rev parameters)

        parameters @ products
        |> List.fold
            (fun total operand ->
                let doubled = body.Define(fun result -> Binary(result, Alu64, Mul, total, lit 31UL))
                body.Define(fun result -> Binary(result, Alu64, Sub, doubled, operand)))
            called)

let private fold31 start values : uint64 =
    values |> List.fold (fun total value -> total * 31UL - value) start

/// Mixes five parameters in order, so swapped arguments change the result.
let private mixing: Function =
    leaf 2 5 (fun body parameters ->
        parameters
        |> List.fold
            (fun total operand ->
                let scaled = body.Define(fun result -> Binary(result, Alu64, Mul, total, lit 31UL))
                body.Define(fun result -> Binary(result, Alu64, Sub, scaled, operand)))
            (lit 1UL))

[<Fact>]
let ``spilled values and five arguments survive a call`` () : Task =
    task {
        let program = computing "pressure" 5 1 [ pressure; mixing ] (fun body inputs -> [ body.Call(1, inputs) ])

        do!
            Reference.edges @ Reference.randomWords 25
            |> List.windowed 5
            |> List.map (fun inputs ->
                let products = factors |> List.mapi (fun index factor -> inputs[index % 5] * factor)
                computes inputs [ fold31 (fold31 1UL (List.rev inputs)) (inputs @ products) ])
            |> agree program
    }

// ---- Stack ----

[<Literal>]
let private LargeSlotBytes = 4000u

/// Keeps p0 in the first and the last word of a large slot across a call to `callee`, if there is one.
let private framed id (callee: int voption) : Function =
    let body = Body(10, 3, 1)
    body.Add(StackAlloc(v 2, SlotId 0))
    body.Add(StackAsRegion(v 3, v 2))
    let last = lit (uint64 LargeSlotBytes - 8UL)
    let complement = body.Define(fun result -> Unary(result, Alu64, Not, use' 0))
    body.Store(Bits64, lit 0UL, use' 0)
    body.Store(Bits64, last, complement)

    let below =
        match callee with
        | ValueSome callee -> body.Call(callee, [ complement ])
        | ValueNone -> lit 0UL

    let first = body.Load(Bits64, lit 0UL)
    let final = body.Load(Bits64, last)
    body.Add(StackFree(v body.Region))
    let scaled = body.Define(fun result -> Binary(result, Alu64, Mul, first, lit 5UL))
    let mixed = body.Define(fun result -> Binary(result, Alu64, Sub, scaled, final))
    let total = body.Define(fun result -> Binary(result, Alu64, Add, mixed, below))

    internalFunction id [ bv64 ] [ slot 0 LargeSlotBytes 16u ]
    <| [ block 0 [ param 0 bv64; param 1 CuToken ] body.Instructions (Return([ total ], v body.Cu)) ]

[<Fact>]
let ``whole frames are usable and separate`` () : Task =
    task {
        let callees = [ framed 1 (ValueSome 2); framed 2 ValueNone ]
        let program = computing "frames" 1 1 callees (fun body inputs -> [ body.Call(1, inputs) ])

        let planned = Planner.plan program |> orFail
        let frames = planned.Functions |> List.map _.Frame.FrameBytes
        Assert.Contains(Limits.MaxFrameBytes, frames)

        let own x = x * 5UL - ~~~x
        do! Reference.edges |> List.map (fun a -> computes [ a ] [ own a + own ~~~a ]) |> agree program
    }

// ---- Ways to end ----

/// Returns the account's first word as the program's status.
let returningStatus: Module =
    let accountBytes = 8
    let region = inputRegion accountBytes
    let body = Body(2, 0, 1)
    let status = body.Load(Bits64, lit (uint64 Leana.DiffFuzz.SealevelInput.DataOffset))

    let code =
        block 0 [ param 0 region; param 1 CuToken ] body.Instructions
        <| Return([ status; use' body.Region ], v 1)

    programOf "status" [ entryOf accountBytes [] [ code ] ]

[<Fact>]
let ``return values agree in all the bits Agave reports`` () : Task =
    task {
        let codes = [ 1UL; 2UL; 0x7FFFFFFFUL; 0x80000000UL; 0xFFFFFFFFUL; 0x100000000UL ]

        do!
            (words [ 0UL ], Data(words [ 0UL ]))
            :: (codes |> List.map (fun code -> words [ code ], Status code))
            |> agree returningStatus
    }

[<Fact>]
let ``a trap ends both programs, and later inputs still run`` () : Task =
    task {
        let accountBytes = 8
        let region = inputRegion accountBytes
        let body = Body(2, 0, 1)
        let first = body.Load(Bits64, lit (uint64 Leana.DiffFuzz.SealevelInput.DataOffset))
        let next target = goto target [ use' body.Region; use' 1 ]

        let blocks =
            [ block 0 [ param 0 region; param 1 CuToken ] body.Instructions
              <| BranchIf(when64 Eq first (lit 0UL), next 1, next 2)
              block 1 [ param 10 region; param 11 CuToken ] [] (TrapAbort 1u)
              block 2 [ param 20 region; param 21 CuToken ] [] (Return([ lit 0UL; use' 20 ], v 21)) ]

        let survives = words [ 7UL ], Data(words [ 7UL ])
        let traps = words [ 0UL ], Abort
        do! agree (programOf "trap" [ entryOf accountBytes [] blocks ]) [ survives; traps; traps; survives; traps ]
    }
