module Leana.Frontend.Tests.Support

open Leana.LLIR
open Leana.Frontend
open Xunit

let accept (source: string) : ValidatedModule =
    match Compiler.compile source with
    | Ok compiled -> compiled
    | Error error -> failwith $"line {error.Position.Line}, column {error.Position.Column}: {error.Fault}"

let functionNamed (name: string) (compiled: ValidatedModule) : Function =
    compiled.Module.Functions |> List.find (fun func -> func.Name = name)

/// The only function of a source that has one.
let onlyFunction (source: string) : Function = (accept source).Module.Functions |> List.exactlyOne

let instructions (func: Function) : Instruction list = func.Blocks |> List.collect _.Instructions

/// Requires exactly this fault at exactly this place.
let rejects (line: int) (column: int) (fault: FrontendFault) (source: string) : unit =
    match Compiler.compile source with
    | Ok _ -> Assert.Fail $"expected {fault}, but the source was accepted"
    | Error error ->
        Assert.Equal(fault, error.Fault)
        Assert.Equal({ Line = line; Column = column }, error.Position)

let regionType (length: uint32) (permission: Permission) : ValueType =
    Region
        { Length = length
          Align = 1u
          Permission = permission
          Window = ValueNone }

/// Reads two numbers from the input, calls two helpers, branches, and writes the answer back
/// through a split region.
[<Literal>]
let Sample =
    "-- Largest of two sums, signed, stored at offset 16.
def mix (a : BitVec 64) (b : BitVec 64) : BitVec 64 :=
  let low := trunc32 a * 3;
  (zext low ^^^ b) + 0x10

def largest (a : BitVec 64) (b : BitVec 64) : BitVec 64 :=
  if sgt a b then a else b

def save (@1 r : LinearRegion 16 RW) (value : BitVec 64) : LinearRegion 16 RW :=
  store_u64 r 0 value

export def entry (@1 input : LinearRegion 32 RW) : BitVec 64 × LinearRegion 32 RW :=
  let (a, input) := load_u64 input 0;
  let (b, input) := load_u64 input 8;
  let answer := largest (mix a b) (mix b a);
  let (low, high) := split_at input 16;
  let high := store_u64 high 0 answer;
  (answer, join low high)
"

/// Rows of a theory with two arguments.
let cases (rows: (string * 'T) list) : objnull array list =
    rows |> List.map (fun (source, expected) -> [| box source; box expected |])

/// Requires a `join` to be refused at this place, for this reason, naming its parts like this.
let rejectsJoin
    (line: int)
    (column: int)
    (low: PartName, high: PartName)
    (reason: PartsApart)
    (source: string)
    : unit =
    match Compiler.compile source with
    | Error({ Fault = PartsNotAdjacent(lowPart, highPart, actual) } as error) ->
        Assert.Equal({ Line = line; Column = column }, error.Position)
        Assert.Equal((low, high, reason), (lowPart.Name, highPart.Name, actual))
    | Error error -> Assert.Fail $"expected a refused join, got {error.Fault}"
    | Ok _ -> Assert.Fail "expected a refused join, but the source was accepted"

let extent (offset: int64) (length: uint32) : Extent = { Offset = offset; Length = length }
