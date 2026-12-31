/// Random structured programs over two stack slots, and what the validator must say about each.
///
/// The verdict is worked out on the program's structure, byte by byte, so it shares no code and no
/// method with the validator, which sees only the blocks.
module Leana.LLIR.Tests.GeneratedModules

open Leana.LLIR
open Leana.LLIR.Tests.Fixtures

/// Every access is eight bytes wide.
[<Literal>]
let private Word = 8u

[<Literal>]
let private SlotBytes = 32u

let private slotCount = 2

type Root =
    /// The function's parameter, about which only guards say anything.
    | Input
    /// The counter of an enclosing loop, innermost first.
    | Counter of index: int

type Offset =
    | At of uint32
    | Computed of Root * (BinaryOp * uint64) list

type Statement =
    | Store of slot: int * Offset
    | Load of slot: int * Offset
    | Fill of slot: int * length: uint32
    /// Splits the slot, stores into the upper part and joins it again.
    | StoreHigh of slot: int * at: uint32 * offset: uint32
    | Reopen of slot: int
    /// Divides by the input.
    | Divide
    /// Runs the first list if the input is below the limit.
    | If of limit: uint64 * Statement list * Statement list
    | Loop of trips: uint32 * Statement list

// ---- Generation ----

let private wordOffsets = [| 0u; 4u; 8u; 12u; 16u; 24u |]

let rec private generateOffset (random: System.Random) loops : Offset =
    match random.Next 4 with
    | 0
    | 1 -> At(wordOffsets[random.Next wordOffsets.Length])
    | _ ->
        let root = if loops > 0 && random.Next 3 > 0 then Counter(random.Next loops) else Input
        let steps = [| And, 7UL; And, 24UL; Add, 1UL; Add, 12UL; Mul, 8UL; URemNz, 25UL; URemNz, 9UL |]
        let chain = List.init (random.Next 4) (fun _ -> steps[random.Next steps.Length])
        // Most programs should get past the bounds checks, to reach the pass that runs after them.
        Computed(root, (if random.Next 3 = 0 then chain else chain @ [ And, 24UL ]))

let rec private generateStatement (random: System.Random) depth loops : Statement =
    let slot = random.Next slotCount
    let body loops = generateBody random (depth - 1) loops

    match random.Next(if depth > 0 then 12 else 8) with
    | 0 -> Load(slot, generateOffset random loops)
    | 1
    | 2 -> Store(slot, generateOffset random loops)
    | 3
    | 4 -> Fill(slot, if random.Next 2 = 0 then SlotBytes else uint32 (random.Next(1, int SlotBytes)))
    | 5 -> StoreHigh(slot, 8u, wordOffsets[random.Next 4])
    | 6 -> if random.Next 3 = 0 then Reopen slot else Fill(slot, SlotBytes)
    | 7 -> if random.Next 8 = 0 then Divide else Store(slot, At 0u)
    | 8
    | 9 -> If(uint64 (random.Next 20), body loops, body loops)
    | _ -> Loop(uint32 (random.Next(1, 4)), body (loops + 1))

and private generateBody random depth loops : Statement list =
    List.init (random.Next(1, 5)) (fun _ -> generateStatement random depth loops)

let generate (seed: int) : Statement list =
    let random = System.Random seed
    List.init 2 (fun slot -> if random.Next 2 = 0 then Store(slot, At 0u) else Fill(slot, SlotBytes)) @ generateBody random 3 0

// ---- Verdict ----

type private Known =
    { InputBound: uint64
      InputNonZero: bool
      Counters: uint64 list }

type private Finding =
    | OutOfBounds
    | ZeroDivisor
    | Unwritten of slot: int

type private Bytes = Set<struct (int * uint32)>

let private boundOf known offset : uint64 =
    let apply bound (operator, literal) =
        let unlessWrapped (exact: uint64) = min exact 0xFFFF_FFFFUL
        let bound = min bound 0xFFFF_FFFFUL

        match operator with
        | And -> min bound literal
        | URemNz -> literal - 1UL
        | Add -> unlessWrapped (bound + literal)
        | _ -> unlessWrapped (bound * literal)

    match offset with
    | At literal -> uint64 literal
    | Computed(Input, steps) -> List.fold apply known.InputBound steps
    | Computed(Counter index, steps) -> List.fold apply known.Counters[index] steps

let private span slot first count : Bytes = Set.ofList [ for byte in first .. first + count - 1u -> struct (slot, byte) ]

let private outside known offset length : Finding list =
    if min (boundOf known offset) 0xFFFF_FFFFUL + uint64 Word > uint64 length then [ OutOfBounds ] else []

let rec private judge known (written: Bytes, findings: Finding list) statement : Bytes * Finding list =
    let judgeAll known start body = List.fold (judge known) start body

    match statement with
    | Store(slot, offset) ->
        let added =
            match offset with
            | At first -> span slot first Word
            | Computed _ -> Set.empty

        Set.union written added, outside known offset SlotBytes @ findings
    | Load(slot, offset) ->
        let read =
            match offset with
            | At first -> span slot first Word
            | Computed _ -> span slot 0u SlotBytes

        let unwritten = if Set.isSubset read written then [] else [ Unwritten slot ]
        written, outside known offset SlotBytes @ unwritten @ findings
    | Fill(slot, length) -> Set.union written (span slot 0u length), findings
    | StoreHigh(slot, at, offset) ->
        Set.union written (span slot (at + offset) Word), outside known (At offset) (SlotBytes - at) @ findings
    | Reopen slot -> Set.difference written (span slot 0u SlotBytes), findings
    | Divide -> written, (if known.InputNonZero then findings else ZeroDivisor :: findings)
    | If(limit, whenBelow, otherwise) ->
        // Nothing is below zero, so the validator learns nothing from that guard.
        let below = if limit = 0UL then known.InputBound else min known.InputBound (limit - 1UL)
        let left, findings = judgeAll { known with InputBound = below } (written, findings) whenBelow
        let above = { known with InputNonZero = known.InputNonZero || limit > 0UL }
        let right, findings = judgeAll above (written, findings) otherwise
        Set.intersect left right, findings
    | Loop(trips, body) ->
        let inside = { known with Counters = uint64 trips - 1UL :: known.Counters }

        let rec settle entering =
            let leaving, found = judgeAll inside (entering, findings) body
            let next = Set.intersect entering leaving
            if next = entering then leaving, found else settle next

        settle written

let private violationOf finding : Violation =
    match finding with
    | OutOfBounds -> AccessOutOfBounds SlotBytes
    | ZeroDivisor -> DivisorMayBeZero
    | Unwritten slot -> UninitializedStackRead(SlotId slot)

/// Every violation the validator may report first. None means the module must be accepted. Bytes
/// left unwritten count only once the types and bounds are right, as that pass runs last.
let expected (program: Statement list) : Violation list =
    let nothing =
        { InputBound = System.UInt64.MaxValue
          InputNonZero = false
          Counters = [] }

    let _, findings = List.fold (judge nothing) (Set.empty, []) program

    let isUnwritten finding =
        match finding with
        | Unwritten _ -> true
        | OutOfBounds
        | ZeroDivisor -> false

    let late, early = findings |> List.distinct |> List.partition isUnwritten
    List.map violationOf (if early.IsEmpty then late else early)

// ---- Translation to blocks ----

/// The block being filled. Values are numbers, as in the fixtures.
type private Cursor =
    { Number: int
      Parameters: Parameter list
      Code: Instruction list
      Regions: int list
      Cu: int }

[<Literal>]
let private InputValue = 0

let private slotRegion slot : ValueType =
    Region
        { regionOf SlotBytes Word ReadWrite with
            Window = ValueSome { Slot = SlotId slot; Start = 0u } }

type private Emitter() =
    let mutable lastValue = InputValue
    let mutable lastBlock = 0
    let finished = ResizeArray<Block>()

    member _.Value() : int =
        lastValue <- lastValue + 1
        lastValue

    member _.Block() : int =
        lastBlock <- lastBlock + 1
        lastBlock

    member _.Finished: Block list = List.ofSeq finished

    /// Enters a block that receives `leading`, both regions and the compute-unit token.
    member this.Enter number (leading: Parameter list) : Cursor =
        let regions = List.init slotCount (fun _ -> this.Value())
        let cu = this.Value()

        { Number = number
          Parameters = leading @ List.mapi (fun slot region -> param region (slotRegion slot)) regions @ [ param cu CuToken ]
          Code = []
          Regions = regions
          Cu = cu }

    member _.Leave (cursor: Cursor) terminator : unit =
        let parameters, code = cursor.Parameters, List.rev cursor.Code
        finished.Add { block cursor.Number parameters code terminator with CuCharge = 100UL }

let private handOver (cursor: Cursor) target (leading: Operand list) : Edge =
    goto target (leading @ List.map use' cursor.Regions @ [ use' cursor.Cu ])

let private append instruction (cursor: Cursor) : Cursor =
    { cursor with Code = instruction :: cursor.Code }

let private withRegion slot region (cursor: Cursor) : Cursor =
    { cursor with Regions = List.updateAt slot region cursor.Regions }

/// The offset as an operand, after the instructions that compute it.
let private offsetOperand (emitter: Emitter) (counters: int list) offset cursor : Operand * Cursor =
    match offset with
    | At literal -> lit (uint64 literal), cursor
    | Computed(root, steps) ->
        let start =
            match root with
            | Input -> InputValue
            | Counter index -> counters[index]

        let step (from, cursor) (operator, literal) =
            let result = emitter.Value()
            result, append (Binary(v result, Alu32, operator, use' from, lit literal)) cursor

        let last, cursor = List.fold step (start, cursor) steps
        use' last, cursor

let private openSlot (emitter: Emitter) slot region : Instruction list =
    let token = emitter.Value()
    [ StackAlloc(v token, SlotId slot); StackAsRegion(v region, v token) ]

let private emitSimple (emitter: Emitter) counters (cursor: Cursor) statement : Cursor =
    let next = emitter.Value()

    match statement with
    | Store(slot, offset) ->
        let operand, cursor = offsetOperand emitter counters offset cursor
        append (store64 next cursor.Regions[slot] operand (lit 1UL)) cursor |> withRegion slot next
    | Load(slot, offset) ->
        let operand, cursor = offsetOperand emitter counters offset cursor
        append (load64 (emitter.Value()) next cursor.Regions[slot] operand) cursor |> withRegion slot next
    | Fill(slot, length) ->
        let cu = emitter.Value()

        let fill =
            MemSet
                { DestinationOut = v next
                  Destination = v cursor.Regions[slot]
                  Fill = lit 0UL
                  Length = length
                  Cu = cuFrom cursor.Cu cu }

        { append fill cursor with Cu = cu } |> withRegion slot next
    | StoreHigh(slot, at, offset) ->
        let low, high, stored = emitter.Value(), emitter.Value(), emitter.Value()

        cursor
        |> append (split low high cursor.Regions[slot] at)
        |> append (store64 stored high (lit (uint64 offset)) (lit 1UL))
        |> append (join next low stored)
        |> withRegion slot next
    | Reopen slot ->
        StackFree(v cursor.Regions[slot]) :: openSlot emitter slot next
        |> List.fold (fun cursor instruction -> append instruction cursor) cursor
        |> withRegion slot next
    | Divide -> append (Binary(v next, Alu32, UDivNz, lit 7UL, use' InputValue)) cursor
    | If _
    | Loop _ -> invalidOp "a branch is not a simple statement"

let private when32 left limit : Condition =
    { when64 ULt (use' left) (lit limit) with Width = Alu32 }

let rec private emit (emitter: Emitter) (counters: int list) (cursor: Cursor) statement : Cursor =
    match statement with
    | If(limit, whenBelow, otherwise) ->
        let below, above, merge = emitter.Block(), emitter.Block(), emitter.Block()
        emitter.Leave cursor (BranchIf(when32 InputValue limit, handOver cursor below [], handOver cursor above []))

        for number, body in [ below, whenBelow; above, otherwise ] do
            let last = List.fold (emit emitter counters) (emitter.Enter number []) body
            emitter.Leave last (Branch(handOver last merge []))

        emitter.Enter merge []
    | Loop(trips, body) ->
        let header, latch, exit = emitter.Block(), emitter.Block(), emitter.Block()
        let counter, next = emitter.Value(), emitter.Value()
        emitter.Leave cursor (Branch(handOver cursor header [ lit 0UL ]))
        let last = List.fold (emit emitter (counter :: counters)) (emitter.Enter header [ param counter bv32 ]) body
        emitter.Leave last (Branch(handOver last latch []))
        let turn = emitter.Enter latch [] |> append (Binary(v next, Alu32, Add, use' counter, lit 1UL))

        emitter.Leave
            turn
            (BranchLoopBack
                { MaxTrips = trips
                  Condition = when32 next (uint64 trips)
                  Header = handOver turn header [ use' next ]
                  Exit = handOver turn exit [] })

        emitter.Enter exit []
    | simple -> emitSimple emitter counters cursor simple

let toModule (program: Statement list) : Module =
    let emitter = Emitter()
    let regions = List.init slotCount (fun _ -> emitter.Value())
    let cu = emitter.Value()

    let entry =
        { Number = 0
          Parameters = [ param InputValue bv32; param cu CuToken ]
          Code = regions |> List.mapi (openSlot emitter) |> List.concat |> List.rev
          Regions = regions
          Cu = cu }

    let last = List.fold (emit emitter []) entry program
    let closed = last.Regions |> List.fold (fun cursor region -> append (StackFree(v region)) cursor) last
    emitter.Leave closed (Return([ lit 0UL ], v closed.Cu))

    let target =
        func 0 [ bv32 ] (Single bv64) emitter.Finished
        |> withSlots (List.init slotCount (fun slot' -> slot slot' SlotBytes Word))

    moduleOf
        [ { target with
              Claims =
                  { claims with
                      MaxCu = Limits.MaxCu
                      SyscallMask = Syscalls.mask SolMemset } } ]
