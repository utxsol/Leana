/// The frontend's random ownership programs, run on both targets. Every accepted one must leave the
/// region as `OwnershipModel` says, which shares no code with the frontend, the validator or a
/// backend.
module Leana.DiffFuzz.Tests.OwnershipTests

open System.Threading.Tasks
open Leana.LLIR
open Leana.DiffFuzz
open Leana.DiffFuzz.Interop
open Leana.DiffFuzz.Tests.Harness
open Leana.Frontend.Tests.OwnershipModel
open Xunit

/// How many accepted programs are run, taken in the order of their seeds.
[<Literal>]
let private Programs = 700

/// The region, then the scalar that picks the arms.
[<Literal>]
let private AccountBytes = 72

let private inputBytes = SealevelInput.DataOffset + AccountBytes

let private sourceOf (program: Program) : string =
    $"export def {EntryPoint.Symbol} (@1 input : LinearRegion {inputBytes} RW)
          : BitVec 64 × LinearRegion {inputBytes} RW :=
        let (header, data) := split_at input {SealevelInput.DataOffset};
        let (a, data) := load_u64 data {RegionBytes};
        let (region, rest) := split_at data {RegionBytes};
        (0, join header (join (f region a) rest))
      def f (@1 p0 : LinearRegion {RegionBytes} RW) (a : BitVec 64) : LinearRegion {RegionBytes} RW :=
        {bodyOf program}
        p{program.Result}
      {helpersOf program}"

let private compiled (seed: int) (source: string) : Module =
    match Leana.Frontend.Compiler.compile source with
    | Ok validated -> validated.Module
    | Error error -> failwith $"seed {seed}: {error} for\n{source}"

/// Both ways every tested bit can go, and two mixtures that differ from seed to seed.
let private scalars (seed: int) : uint64 list =
    let random = System.Random seed
    [ 0UL; 0xFFUL; uint64 (random.Next 256); uint64 (random.NextInt64()) ]

let private account (memory: byte array) (scalar: uint64) : byte array =
    Array.append memory (LittleEndian.bytes64 scalar)

let private runs (seed: int) (program: Program) : Task<unit> =
    let memory = Array.init RegionBytes (fun index -> byte (seed + 7 * index))

    scalars seed
    |> List.map (fun scalar ->
        let after = run program scalar memory
        account memory scalar, Data(account after scalar))
    |> agree (compiled seed (sourceOf program))

[<Fact>]
let ``accepted ownership programs do what the model says on both targets`` () : Task =
    let accepted =
        Seq.initInfinite (fun seed -> seed, generate seed)
        |> Seq.filter (fun (_, program) -> program.Verdict = Accepted)
        |> Seq.truncate Programs
        |> List.ofSeq

    task {
        for seed, program in accepted do
            do! runs seed program
    }
