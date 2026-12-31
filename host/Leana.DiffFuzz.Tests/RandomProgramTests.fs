/// Seeded random functions that need more registers than either target has.
///
/// Each one computes in a straight line, calls, and then runs a loop whose edges permute a dozen
/// values. That puts the allocator, the spill slots and the parallel moves of both backends, cycles
/// included, against an interpreter that shares no code with them.
module Leana.DiffFuzz.Tests.RandomProgramTests

open System
open System.Threading.Tasks
open Leana.LLIR
open Leana.LLIR.Tests.Fixtures
open Leana.Codegen.SBPF
open Leana.DiffFuzz.Tests.Harness
open Leana.DiffFuzz.Tests.Programs
open Xunit

[<Literal>]
let private Parameters = 5

/// Values handed from one pass of the loop to the next.
[<Literal>]
let private Carried = 12

[<Literal>]
let private Trips = 3u

/// Combines two earlier values, named by position, into the next one.
type private Step =
    { Width: AluWidth
      Operator: BinaryOp
      Left: int
      Right: int }

type private Plan =
    { Before: Step list
      /// Arguments of a call between the two halves, whose result is the next value.
      CallArguments: int list
      After: Step list
      /// Which values enter the loop.
      Initial: int list
      Body: Step list
      /// Which values of a pass become the next pass's, by position. Often a permutation.
      Next: int list }

let private operators = [| Add; Sub; Mul; And; Or; Xor; Shl; LShr; AShr |]

let private steps (random: Random) (known: int) (count: int) : Step list =
    List.init count (fun index ->
        { Width = (if random.Next 3 = 0 then Alu32 else Alu64)
          Operator = operators[random.Next operators.Length]
          Left = random.Next(known + index)
          Right = random.Next(known + index) })

let private plan (random: Random) : Plan =
    let before, after, body = 14, 8, 6
    let known = Parameters + before + 1 + after
    let shuffled = Array.init (Carried + body) (fun index -> index)
    random.Shuffle shuffled

    { Before = steps random Parameters before
      CallArguments = List.init Parameters (fun _ -> random.Next(Parameters + before))
      After = steps random (Parameters + before + 1) after
      Initial = List.init Carried (fun _ -> random.Next known)
      Body = steps random Carried body
      Next = List.ofArray shuffled[.. Carried - 1] }

// ---- The interpreter ----

let private runSteps (steps: Step list) (values: uint64 list) : uint64 list =
    let next (values: uint64 array) step =
        Array.append values [| Reference.binary step.Width step.Operator values[step.Left] values[step.Right] |]

    steps |> List.fold next (Array.ofList values) |> List.ofArray

let private mix (values: uint64 list) : uint64 =
    values |> List.fold (fun total value -> total * 31UL - value) 1UL

let private interpret (plan: Plan) (inputs: uint64 list) : uint64 =
    let before = runSteps plan.Before inputs
    let called = plan.CallArguments |> List.map (fun index -> before[index]) |> mix
    let outside = runSteps plan.After (before @ [ called ])

    let pass carried =
        let values = runSteps plan.Body carried
        plan.Next |> List.map (fun index -> values[index])

    // The loop leaves with the values of its last pass, before they are permuted again.
    let carried = Seq.fold (fun carried _ -> pass carried) (plan.Initial |> List.map (fun index -> outside[index])) (seq { 2u .. Trips })
    mix (outside @ runSteps plan.Body carried)

// ---- The same as LLIR ----

let private emitSteps (body: Body) (steps: Step list) (values: Operand list) : Operand list =
    let next (values: Operand array) step =
        let left, right = narrowTo body step.Width values[step.Left], narrowTo body step.Width values[step.Right]
        let result = body.Define(fun result -> Binary(result, step.Width, step.Operator, left, right))
        Array.append values [| widenFrom body step.Width result |]

    steps |> List.fold next (Array.ofList values) |> List.ofArray

let private emitMix (body: Body) (values: Operand list) : Operand =
    let next total operand =
        let scaled = body.Define(fun result -> Binary(result, Alu64, Mul, total, lit 31UL))
        body.Define(fun result -> Binary(result, Alu64, Sub, scaled, operand))

    List.fold next (lit 1UL) values

let private emit (mixer: int) (id: int) (plan: Plan) : Function =
    let names = List.init Parameters (fun index -> index)
    let start = Body(100, 0, 50)
    let before = emitSteps start plan.Before (List.map use' names)
    let called = start.Call(mixer, plan.CallArguments |> List.map (fun index -> before[index]))
    let outside = emitSteps start plan.After (before @ [ called ])
    let enter = lit 0UL :: (plan.Initial |> List.map (fun index -> outside[index])) @ [ use' start.Cu ]

    let counter, headerCu, bodyCu, exitCu = 60, 61, 62, 63
    let carried = List.init Carried (fun index -> 70 + index)
    let header = (counter :: carried |> List.map (fun name -> param name bv64)) @ [ param headerCu CuToken ]

    let pass = Body(1000, 0, bodyCu)
    let values = emitSteps pass plan.Body (List.map use' carried)
    let count = pass.Define(fun result -> Binary(result, Alu64, Add, use' counter, lit 1UL))

    let latch =
        BranchLoopBack
            { MaxTrips = Trips
              Condition = when64 ULt count (lit (uint64 Trips))
              Header = goto 1 (count :: (plan.Next |> List.map (fun index -> values[index])) @ [ use' bodyCu ])
              Exit = goto 3 [ use' bodyCu ] }

    let finish = Body(2000, 0, exitCu)
    let result = emitMix finish (outside @ values)

    internalFunction id (List.replicate Parameters bv64) []
    <| [ block 0 ((names |> List.map (fun name -> param name bv64)) @ [ param 50 CuToken ]) start.Instructions
         <| Branch(goto 1 enter)
         block 1 header [] (Branch(goto 2 [ use' headerCu ]))
         block 2 [ param bodyCu CuToken ] pass.Instructions latch
         block 3 [ param exitCu CuToken ] finish.Instructions (Return([ result ], v exitCu)) ]

[<Literal>]
let private FunctionsPerProgram = 8

/// The eight programs over this many words each give most of the 10,000 distinct inputs that
/// docs/LSEC-QA.md section 5 asks runs for, and that the gate counts.
[<Literal>]
let private RandomInputs = 1536

let usesSpillSlots (program: SbpfProgram) : bool =
    program.Text
    |> Array.chunkBySize Isa.SlotBytes
    |> Array.map (BitConverter.ToUInt64 >> Isa.decode)
    |> Array.exists (fun slot ->
        slot.Opcode = Isa.memoryOpcode Isa.ClassStore Bits64 && slot.Destination = Isa.FramePointer)

[<Theory>]
[<InlineData(1)>]
[<InlineData(2)>]
[<InlineData(3)>]
[<InlineData(4)>]
[<InlineData(5)>]
[<InlineData(6)>]
[<InlineData(7)>]
[<InlineData(8)>]
let ``random functions under register pressure match the interpreter`` (seed: int) : Task =
    task {
        let random = Random seed
        let plans = List.init FunctionsPerProgram (fun _ -> plan random)
        let mixer = FunctionsPerProgram + 1

        let callees =
            leaf mixer Parameters (fun body parameters -> emitMix body parameters)
            :: (plans |> List.mapi (fun index plan -> emit mixer (index + 1) plan))

        let program =
            computing $"random_{seed}" Parameters plans.Length callees (fun body inputs ->
                plans |> List.mapi (fun index _ -> body.Call(index + 1, inputs)))

        let compiled = SbpfCompiler.compile (validated program) Leana.DiffFuzz.EntryPoint.Symbol |> orFail
        Assert.True(usesSpillSlots compiled)

        do!
            Reference.edges @ Reference.randomWordsFor seed RandomInputs
            |> List.windowed Parameters
            |> List.map (fun inputs -> computes inputs (plans |> List.map (fun plan -> interpret plan inputs)))
            |> agree program
    }
