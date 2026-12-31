/// Builds the LLIR of test programs.
module Leana.DiffFuzz.Tests.Programs

open Leana.LLIR
open Leana.LLIR.Tests.Fixtures
open Leana.DiffFuzz

/// Straight-line code under construction: fresh value names, and the current name of the region and
/// of the CuToken, which every use changes.
type Body(firstId: int, region: int, cu: int) =
    let code = ResizeArray<Instruction>()
    let mutable next = firstId
    let mutable region = region
    let mutable cu = cu

    member _.Instructions: Instruction list = List.ofSeq code
    member _.Region: int = region
    member _.Cu: int = cu
    member _.Add(instruction: Instruction) : unit = code.Add instruction

    member _.Fresh() : int =
        next <- next + 1
        next - 1

    /// Adds an instruction with one result and returns that result.
    member body.Define(make: ValueId -> Instruction) : Operand =
        let result = body.Fresh()
        body.Add(make (v result))
        use' result

    member body.Load(width: ScalarWidth, offset: Operand) : Operand =
        let result, after = body.Fresh(), body.Fresh()

        body.Add(
            RegionLoad
                { Result = v result
                  RegionOut = v after
                  Region = v region
                  Offset = offset
                  Width = width }
        )

        region <- after
        use' result

    member body.Store(width: ScalarWidth, offset: Operand, source: Operand) : unit =
        let after = body.Fresh()

        body.Add(
            RegionStore
                { RegionOut = v after
                  Region = v region
                  Offset = offset
                  Width = width
                  Source = source }
        )

        region <- after

    /// Replaces the region by what `make` turns it into.
    member body.Rename(make: int -> int -> Instruction) : unit =
        let after = body.Fresh()
        body.Add(make after region)
        region <- after

    /// Adds an instruction that uses up the CuToken and gives back another.
    member body.Spend(make: CuThread -> Instruction) : unit =
        let after = body.Fresh()
        body.Add(make (cuFrom cu after))
        cu <- after

    /// A syscall that is lent the current region ahead of the regions among `others`, and gives all of
    /// them back: the current one under a new name, the rest as `othersOut`.
    member body.SyscallWithRegion(syscall: Syscall, others: Operand list, othersOut: ValueId list) : unit =
        let result, lent = body.Fresh(), body.Fresh()

        body.Spend(fun thread ->
            SyscallStatic
                { Result = v result
                  RegionsOut = v lent :: othersOut
                  Syscall = syscall
                  Arguments = use' region :: others
                  Cu = thread })

        region <- lent

    /// Calls a function that returns a scalar and takes and gives back the current region, which
    /// `arguments` places among its parameters.
    member body.CallWithRegion(callee: int, arguments: Operand -> Operand list) : Operand =
        let result, after = body.Fresh(), body.Fresh()

        body.Spend(fun thread ->
            CallDirect
                { Results = [ v result; v after ]
                  Callee = FunctionId callee
                  Arguments = arguments (use' region)
                  Cu = thread })

        region <- after
        use' result

    member body.Call(callee: int, arguments: Operand list) : Operand =
        let result = body.Fresh()

        body.Spend(fun thread ->
            CallDirect
                { Results = [ v result ]
                  Callee = FunctionId callee
                  Arguments = arguments
                  Cu = thread })

        use' result

/// A 64-bit value made 32 bits wide, or left alone.
let narrowTo (body: Body) (width: AluWidth) (operand: Operand) : Operand =
    match width, operand with
    | Alu64, _ -> operand
    | Alu32, Value value -> body.Define(fun result -> Truncate(result, Bits32, value))
    | Alu32, Literal literal -> Literal(literal &&& 0xFFFFFFFFUL)

/// A result of an ALU operation as a `bv64`.
let widenFrom (body: Body) (width: AluWidth) (operand: Operand) : Operand =
    match width, operand with
    | Alu32, Value value -> body.Define(fun result -> ZeroExtend(result, value))
    | (Alu32 | Alu64), _ -> operand

let inputRegion (accountBytes: int) : ValueType =
    Region(regionOf (uint32 (SealevelInput.DataOffset + accountBytes)) 8u ReadWrite)

let private planned (target: Function) (slots: StackSlot list) : Function =
    { target with
        Frame = Planner.frameOf slots
        Claims = Planner.unplanned }

/// The entry of a program over an account of this size, from blocks that take the region as value 0
/// and the CuToken as value 1.
let entryOf (accountBytes: int) (slots: StackSlot list) (blocks: Block list) : Function =
    let region = inputRegion accountBytes

    { planned (func 0 [ region ] (Pair(bv64, region)) blocks) slots with
        Name = EntryPoint.Symbol }

let private splitData low high region =
    split low high region (uint32 SealevelInput.DataOffset)

/// An entry of one block. `write` sees a region that covers exactly the account data.
let entry (accountBytes: int) (slots: StackSlot list) (write: Body -> unit) : Function =
    let header, joined = 2, 3
    let body = Body(5, 4, 1)
    body.Add(splitData header 4 0)
    write body
    body.Add(join joined header body.Region)

    let code =
        block 0 [ param 0 (inputRegion accountBytes); param 1 CuToken ] body.Instructions
        <| Return([ lit 0UL; use' joined ], v body.Cu)

    entryOf accountBytes slots [ code ]

let programOf (name: string) (functions: Function list) : Module =
    { moduleOf functions with Name = name }

[<Literal>]
let private WordBytes = 8

/// A function that no other module can call.
let internalFunction (id: int) parameters (slots: StackSlot list) (blocks: Block list) : Function =
    { planned (func id parameters (Single bv64) blocks) slots with
        Visibility = Internal }

/// An internal function of one block that takes `scalars` `bv64` values with a region among them, at
/// position `regionAt`, and returns a scalar paired with that region.
let pairFunction (number: int) (region: ValueType) (regionAt: int) (scalars: int) (write: Body -> Operand list -> Operand) : Function =
    let count = scalars + 1
    let types = List.replicate scalars bv64 |> List.insertAt regionAt region
    let body = Body(count + 1, regionAt, count)
    let result = write body (List.init count id |> List.removeAt regionAt |> List.map use')

    let code =
        block 0 (List.mapi param types @ [ param count CuToken ]) body.Instructions
        <| Return([ result; use' body.Region ], v body.Cu)

    { internalFunction number types [] [ code ] with Returns = Pair(bv64, region) }

/// An internal function of one block over `bv64` parameters 0, 1, ...
let leaf (id: int) (parameters: int) (write: Body -> Operand list -> Operand) : Function =
    let names = List.init parameters (fun index -> index)
    let body = Body(parameters + 2, parameters + 1, parameters)
    let result = write body (names |> List.map use')
    let signature = names |> List.map (fun name -> param name bv64)

    internalFunction id (List.replicate parameters bv64) []
    <| [ block 0 (signature @ [ param parameters CuToken ]) body.Instructions (Return([ result ], v body.Cu)) ]

/// A program that loads `inputs` words from the account and writes `outputs` words behind them.
let computing name (inputs: int) (outputs: int) callees (compute: Body -> Operand list -> Operand list) : Module =
    let write (body: Body) =
        let loaded = List.init inputs (fun index -> body.Load(Bits64, lit (uint64 (index * WordBytes))))
        let results = compute body loaded

        if results.Length <> outputs then
            failwith $"{name} computes {results.Length} results, not {outputs}"

        results
        |> List.iteri (fun index result -> body.Store(Bits64, lit (uint64 ((inputs + index) * WordBytes)), result))

    programOf name (entry ((inputs + outputs) * WordBytes) [] write :: callees)
