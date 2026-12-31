/// Internal calls that return a pair: r0 and r1 on sBPF, rax and rdx natively (docs/LSBPF.md
/// section 3). Expected values come from an interpreter in this file.
module Leana.DiffFuzz.Tests.PairReturnTests

open System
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
let private WordBytes = 8

/// Account words every program here works on.
[<Literal>]
let private Words = 8

let private region: ValueType = inputRegion (Words * WordBytes)

/// The offset of an account word in the whole input region.
let private at (word: int) : Operand = lit (uint64 (SealevelInput.DataOffset + word * WordBytes))

/// An entry that never splits its region, so that calls can take and return all of it.
let private wholeEntry (write: Body -> unit) : Function =
    let body = Body(2, 0, 1)
    write body

    entryOf (Words * WordBytes) []
    <| [ block 0 [ param 0 region; param 1 CuToken ] body.Instructions (Return([ lit 0UL; use' body.Region ], v body.Cu)) ]

let private binary (body: Body) operator left right : Operand =
    body.Define(fun result -> Binary(result, Alu64, operator, left, right))

/// Runs a program over accounts made from edge values and random words.
let private agreesWith (name: string) functions (model: uint64 array -> unit) : Task<unit> =
    Reference.edges @ Reference.randomWords 24
    |> List.windowed Words
    |> List.map (fun before ->
        let after = Array.ofList before
        model after
        words before, Data(words (List.ofArray after)))
    |> agree (programOf name functions)

// ---- Moves between r0, r1 and the arguments ----

/// The scalar arrives in r1, where the region must leave.
[<Fact>]
let ``results that trade places with arguments are not lost`` () : Task =
    task {
        let same = pairFunction 1 region 1 1 (fun _ scalars -> scalars[0])

        let entry =
            wholeEntry (fun body ->
                let first = body.Load(Bits64, at 0)
                let second = body.CallWithRegion(1, (fun region -> [ first; region ]))
                body.Store(Bits64, at 1, second))

        do! agreesWith "trade" [ entry; same ] (fun words -> words[1] <- words[0])
    }

/// The first call's results are the second one's arguments, in both orders.
[<Fact>]
let ``results feed the next call's arguments`` () : Task =
    task {
        let takesRegionFirst =
            pairFunction 1 region 0 1 (fun body scalars ->
                let loaded = body.Load(Bits64, at 0)
                body.Store(Bits64, at 0, scalars[0])
                binary body Sub loaded scalars[0])

        let takesRegionLast =
            pairFunction 2 region 1 1 (fun body scalars ->
                let loaded = body.Load(Bits64, at 1)
                body.Store(Bits64, at 1, scalars[0])
                binary body Xor scalars[0] loaded)

        let entry =
            wholeEntry (fun body ->
                let first = body.CallWithRegion(1, (fun region -> [ region; lit 7UL ]))
                let second = body.CallWithRegion(2, (fun region -> [ first; region ]))
                let third = body.CallWithRegion(1, (fun region -> [ region; second ]))
                body.Store(Bits64, at 2, third))

        do!
            agreesWith "feed" [ entry; takesRegionFirst; takesRegionLast ] (fun words ->
                let first = words[0] - 7UL
                let second = first ^^^ words[1]
                words[1] <- first
                words[0] <- second
                words[2] <- 7UL - second)
    }

/// Passes the callee's results on, one changed and one not, without a use in between.
[<Fact>]
let ``results are returned again by every level of a nest`` () : Task =
    task {
        // The region changes places with the scalar at every level.
        let regionAt level = level % 2

        let deepest =
            pairFunction 1 region (regionAt 1) 1 (fun body scalars ->
                let loaded = body.Load(Bits64, at 0)
                body.Store(Bits64, at 1, loaded)
                binary body Add loaded scalars[0])

        let callLevel (body: Body) level scalar =
            body.CallWithRegion(level, (fun region -> List.insertAt (regionAt level) region [ scalar ]))

        let passOn level =
            pairFunction level region (regionAt level) 1 (fun body scalars ->
                let result = callLevel body (level - 1) scalars[0]
                if level % 3 = 0 then binary body Mul result (lit 3UL) else result)

        let depth = 6

        let levels = [ 2..depth ] |> List.map passOn
        let entry = wholeEntry (fun body -> body.Store(Bits64, at 2, callLevel body depth (lit 5UL)))

        do!
            agreesWith "nest" (entry :: deepest :: levels) (fun words ->
                words[1] <- words[0]
                words[2] <- (words[0] + 5UL) * 3UL * 3UL)
    }

/// The VM reads r0 alone when a program ends, so its entry does not spend a unit on r1.
[<Fact>]
let ``the program's own exit still costs two units`` () =
    let program = programOf "exit" [ wholeEntry ignore ]
    let compiled = SbpfCompiler.compile (validated program) EntryPoint.Symbol |> orFail
    Assert.Equal(2UL, compiled.WorstCaseCu)

// ---- Random programs ----

/// Takes two scalars, changes one account word, may call an earlier helper, and returns a pair.
type private Helper =
    { RegionAt: int
      Operator: BinaryOp
      LoadFrom: int
      StoreTo: int
      Nested: int voption }

type private Step =
    | Combine of BinaryOp * left: int * right: int
    | CallHelper of helper: int * left: int * right: int

let private operators = [| Add; Sub; Mul; And; Or; Xor |]

let private helpers (random: Random) : Helper list =
    List.init 6 (fun index ->
        { RegionAt = index % 3
          Operator = operators[random.Next operators.Length]
          LoadFrom = random.Next Words
          StoreTo = random.Next Words
          Nested = if index > 0 && random.Next 2 = 0 then ValueSome(random.Next index) else ValueNone })

/// Enough steps that most values must be spilled across the calls.
[<Literal>]
let private Steps = 24

[<Literal>]
let private Inputs = 3

let private steps (random: Random) : Step list =
    List.init Steps (fun index ->
        let earlier () = random.Next(Inputs + index)

        if random.Next 3 = 0 then
            CallHelper(random.Next 6, earlier (), earlier ())
        else
            Combine(operators[random.Next operators.Length], earlier (), earlier ()))

let rec private runHelper (all: Helper list) (index: int) (words: uint64 array) left right : uint64 =
    let helper = all[index]
    let mixed = Reference.binary Alu64 helper.Operator left words[helper.LoadFrom]
    let stored = mixed * 31UL - right
    words[helper.StoreTo] <- stored

    match helper.Nested with
    | ValueSome inner -> runHelper all inner words stored mixed ^^^ stored
    | ValueNone -> mixed + stored

let private runSteps all (steps: Step list) (words: uint64 array) : uint64 =
    let next (values: uint64 list) step =
        match step with
        | Combine(operator, left, right) -> values @ [ Reference.binary Alu64 operator values[left] values[right] ]
        | CallHelper(helper, left, right) -> values @ [ runHelper all helper words values[left] values[right] ]

    steps
    |> List.fold next (List.ofArray words[.. Inputs - 1])
    |> List.fold (fun total value -> total * 31UL - value) 1UL

/// Helper `index` is function `index + 1`.
let private callHelper (body: Body) (all: Helper list) index left right : Operand =
    body.CallWithRegion(index + 1, (fun region -> List.insertAt all[index].RegionAt region [ left; right ]))

let private emitMix (body: Body) (total: Operand) (value: Operand) : Operand =
    binary body Sub (binary body Mul total (lit 31UL)) value

let private emitHelper (all: Helper list) (index: int) : Function =
    let helper = all[index]

    pairFunction (index + 1) region helper.RegionAt 2 (fun body scalars ->
        let mixed = binary body helper.Operator scalars[0] (body.Load(Bits64, at helper.LoadFrom))
        let stored = emitMix body mixed scalars[1]
        body.Store(Bits64, at helper.StoreTo, stored)

        match helper.Nested with
        | ValueSome inner -> binary body Xor (callHelper body all inner stored mixed) stored
        | ValueNone -> binary body Add mixed stored)

let private emitDriver (id: int) (all: Helper list) (steps: Step list) : Function =
    pairFunction id region 0 0 (fun body _ ->
        let next (values: Operand list) step =
            match step with
            | Combine(operator, left, right) -> values @ [ binary body operator values[left] values[right] ]
            | CallHelper(helper, left, right) -> values @ [ callHelper body all helper values[left] values[right] ]

        let inputs = List.init Inputs (fun word -> body.Load(Bits64, at word))
        List.fold next inputs steps |> List.fold (emitMix body) (lit 1UL))

[<Theory>]
[<InlineData(1)>]
[<InlineData(2)>]
[<InlineData(3)>]
[<InlineData(4)>]
[<InlineData(5)>]
[<InlineData(6)>]
[<InlineData(7)>]
[<InlineData(8)>]
let ``random nests of pair calls under register pressure match the interpreter`` (seed: int) : Task =
    task {
        let random = Random seed
        let all = helpers random
        let steps = steps random
        let driver = all.Length + 1

        let entry =
            wholeEntry (fun body -> body.Store(Bits64, at (Words - 1), body.CallWithRegion(driver, List.singleton)))

        let functions = entry :: emitDriver driver all steps :: List.init all.Length (emitHelper all)

        let compiled = SbpfCompiler.compile (validated (programOf "pairs" functions)) EntryPoint.Symbol |> orFail
        Assert.True(RandomProgramTests.usesSpillSlots compiled)
        do! agreesWith $"pairs_{seed}" functions (fun words -> words[Words - 1] <- runSteps all steps words)
    }
