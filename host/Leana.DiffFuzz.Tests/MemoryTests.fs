/// Loads, stores, bulk operations, constants and the input buffer itself.
module Leana.DiffFuzz.Tests.MemoryTests

open System
open System.Threading.Tasks
open Leana.LLIR
open Leana.LLIR.Tests.Fixtures
open Leana.DiffFuzz
open Leana.DiffFuzz.Tests.Harness
open Leana.DiffFuzz.Tests.Programs
open Xunit

let private random = Random 20261231

let private randomBytes (count: int) : byte array =
    let bytes = Array.zeroCreate<byte> count
    random.NextBytes bytes
    bytes

let private copy destinationOut sourceOut destination source length : CuThread -> Instruction =
    fun thread ->
        MemCopyDisjoint
            { DestinationOut = v destinationOut
              SourceOut = v sourceOut
              Destination = v destination
              Source = v source
              Length = length
              Cu = thread }

// ---- The input buffer ----

/// Everything after the reallocation space: rent epoch, instruction length and program ID.
[<Literal>]
let private TailBytes = 48

[<Literal>]
let private ReallocBytes = 10_240

/// Copies the serialized header and tail into the account, and so shows what LiteSVM passed in.
let private echo: Module =
    let headerBytes = SealevelInput.DataOffset
    let accountBytes = headerBytes + TailBytes
    let region = inputRegion (accountBytes + ReallocBytes + TailBytes)
    let body = Body(100, 0, 1)
    body.Add(split 10 11 0 (uint32 headerBytes))
    body.Add(split 12 13 11 (uint32 headerBytes))
    body.Add(split 14 15 13 (uint32 TailBytes))
    body.Add(split 16 17 15 (uint32 ReallocBytes))
    body.Spend(copy 22 20 12 10 (uint32 headerBytes))
    body.Spend(copy 24 27 14 17 (uint32 TailBytes))
    body.Add(join 30 16 27)
    body.Add(join 31 24 30)
    body.Add(join 32 22 31)
    body.Add(join 33 20 32)

    let code =
        block 0 [ param 0 region; param 1 CuToken ] body.Instructions (Return([ lit 0UL; use' 33 ], v body.Cu))

    programOf "echo" [ entryOf (accountBytes + ReallocBytes + TailBytes) [] [ code ] ]

[<Fact>]
let ``both targets get the same input bytes`` () : Task =
    task {
        let account = Array.zeroCreate<byte> (SealevelInput.DataOffset + TailBytes)
        let input = SealevelInput.build account
        let tail = input[input.Length - TailBytes ..]
        do! agree echo [ account, Data(Array.append input[.. SealevelInput.DataOffset - 1] tail) ]
    }

// ---- Loads and stores ----

let private widths = [ Bits8; Bits16; Bits32; Bits64 ]

[<Literal>]
let private FieldBytes = 16

/// The bytes a store of `value` at `offset` puts into a 16-byte field.
let private stored width (offset: int) (value: byte array) : byte array =
    let field = Array.zeroCreate<byte> FieldBytes
    Array.blit value 0 field offset (int (Widths.bytes width))
    field

[<Fact>]
let ``loads and stores agree at every alignment`` () : Task =
    task {
        let accesses = List.allPairs widths [ 0..8 ]

        // Each access moves bytes from the source field to a field of its own, at the same offset.
        let write (body: Body) =
            accesses
            |> List.iteri (fun index (width, offset) ->
                let loaded = body.Load(width, lit (uint64 offset))
                body.Store(width, lit (uint64 (FieldBytes * (index + 1) + offset)), loaded))

        let accountBytes = FieldBytes * (accesses.Length + 1)

        do!
            List.init 16 (fun _ -> randomBytes FieldBytes)
            |> List.map (fun source ->
                let fields = accesses |> List.map (fun (width, offset) -> stored width offset source[offset..])
                Array.append source (Array.zeroCreate (accountBytes - FieldBytes)), Data(Array.concat (source :: fields)))
            |> agree (programOf "alignments" [ entry accountBytes [] write ])
    }

[<Fact>]
let ``run-time offsets reach the same bytes`` () : Task =
    task {
        // Offsets 0 to 31 into a 40-byte source, and one result word per width.
        let sourceBytes, firstResult = 40, 48

        let write (body: Body) =
            let raw = body.Load(Bits64, lit (uint64 sourceBytes))
            let offset = body.Define(fun result -> Binary(result, Alu64, And, raw, lit 31UL))

            let narrow =
                match offset with
                | Value offset -> body.Define(fun result -> Truncate(result, Bits32, offset))
                | Literal _ -> offset

            widths
            |> List.iteri (fun index width ->
                let loaded = body.Load(width, narrow)
                body.Store(width, lit (uint64 (firstResult + 8 * index)), loaded))

        do!
            [ 0..31 ]
            |> List.map (fun offset ->
                let head = Array.append (randomBytes sourceBytes) (LittleEndian.bytes64 (uint64 offset + 0xFF00UL))

                let results =
                    widths
                    |> List.map (fun width -> Array.truncate 8 (stored width 0 head[offset..]))
                    |> Array.concat

                Array.append head (Array.zeroCreate results.Length), Data(Array.append head results))
            |> agree (programOf "offsets" [ entry (firstResult + 32) [] write ])
    }

// ---- Bulk operations ----

/// Copies `length` bytes, fills as many, and compares the two halves of the source.
let private bulk (length: uint32) : Module =
    let write (body: Body) =
        let source, rest = body.Fresh(), body.Fresh()
        body.Add(split source rest body.Region length)
        let copied, rest2 = body.Fresh(), body.Fresh()
        body.Add(split copied rest2 rest length)
        let filled, result = body.Fresh(), body.Fresh()
        body.Add(split filled result rest2 length)
        let copiedOut, sourceOut, filledOut = body.Fresh(), body.Fresh(), body.Fresh()
        body.Spend(copy copiedOut sourceOut copied source length)

        body.Spend(fun thread ->
            MemSet
                { DestinationOut = v filledOut
                  Destination = v filled
                  Fill = lit 0xC3UL
                  Length = length
                  Cu = thread })

        let compared, left, right = body.Fresh(), body.Fresh(), body.Fresh()

        body.Spend(fun thread ->
            MemCompare
                { Result = v compared
                  LeftOut = v left
                  RightOut = v right
                  Left = v copiedOut
                  Right = v filledOut
                  Length = length
                  Cu = thread })

        let resultOut = body.Fresh()

        body.Add(
            RegionStore
                { RegionOut = v resultOut
                  Region = v result
                  Offset = lit 0UL
                  Width = Bits32
                  Source = use' compared }
        )

        let tail, tail2 = body.Fresh(), body.Fresh()
        body.Add(join tail right resultOut)
        body.Add(join tail2 left tail)
        body.Rename(fun whole _ -> join whole sourceOut tail2)

    programOf $"bulk_{length}" [ entry (3 * int length + 8) [] write ]

/// Zero, or the first non-zero difference of two bytes, as `sol_memcmp_` returns it.
let private memcmp (left: byte array) (right: byte array) : int32 =
    Array.zip left right
    |> Array.map (fun (a, b) -> int32 a - int32 b)
    |> Array.tryFind (fun difference -> difference <> 0)
    |> Option.defaultValue 0

[<Theory>]
[<InlineData(1u)>]
[<InlineData(7u)>]
[<InlineData(64u)>]
[<InlineData(1000u)>]
let ``bulk memory operations agree`` (length: uint32) : Task =
    task {
        let size = int length
        let fill = Array.replicate size 0xC3uy
        let lastByteDiffers = Array.append (Array.replicate (size - 1) 0xC3uy) [| 0xC4uy |]

        do!
            [ fill; lastByteDiffers; Array.zeroCreate size; randomBytes size; randomBytes size ]
            |> List.map (fun source ->
                let result = Array.append (BitConverter.GetBytes(memcmp source fill)) (Array.zeroCreate 4)
                Array.append source (Array.zeroCreate (2 * size + 8)), Data(Array.concat [ source; source; fill; result ]))
            |> agree (bulk length)
    }

// ---- Read-only data ----

let private symbol id (offset: uint32) (align: uint32) (bytes: byte list) : RodataSymbol =
    { Id = RodataId id
      Name = $"constant_{id}"
      Offset = offset
      Align = align
      Bytes = bytes }

/// Reads one whole constant and returns it as 64 bits.
let private readConstant (body: Body) (constant: RodataSymbol) start width : Operand =
    let view, value, after = body.Fresh(), body.Fresh(), body.Fresh()

    body.Add(
        RegionFromRodata
            { Region = v view
              Symbol = constant.Id
              Start = start
              Length = Widths.bytes width }
    )

    body.Add(
        RegionLoad
            { Result = v value
              RegionOut = v after
              Region = v view
              Offset = lit 0UL
              Width = width }
    )

    body.Add(RodataRelease(v after))

    if width = Bits64 then
        use' value
    else
        body.Define(fun result -> ZeroExtend(result, v value))

[<Fact>]
let ``constants at 8, 16 and the tail read back exactly`` () : Task =
    task {
        let first = symbol 0 8u 8u [ 0x11uy .. 0x18uy ]
        let second = symbol 1 16u 8u [ 0xF1uy .. 0xF8uy ]
        // Ends the section at byte 29, so the file pads it with three zeros.
        let tail = symbol 2 24u 1u [ 0xA1uy .. 0xA5uy ]

        let program =
            computing "constants" 1 4 [] (fun body _ ->
                [ readConstant body first 0u Bits64
                  readConstant body second 0u Bits64
                  readConstant body tail 0u Bits32
                  readConstant body tail 4u Bits8 ])

        do!
            [ computes [ 9UL ] [ 0x1817161514131211UL; 0xF8F7F6F5F4F3F2F1UL; 0xA4A3A2A1UL; 0xA5UL ] ]
            |> agree { program with Rodata = [ first; second; tail ] }
    }

[<Fact>]
let ``the validator refuses constants at addresses 0 to 7`` () =
    for offset in 0u .. 7u do
        let guarded = symbol 0 offset 1u [ 0xEEuy ]
        let program = computing "guard" 1 1 [] (fun body _ -> [ readConstant body guarded 0u Bits8 ])

        match Planner.plan { program with Rodata = [ guarded ] } |> Result.bind Validator.validate with
        | Error error -> Assert.Equal(RodataBelowNullGuard offset, error.Violation)
        | Ok _ -> Assert.Fail $"offset {offset} was accepted"
