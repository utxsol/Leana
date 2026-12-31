/// The emitted file against the field tables of docs/LELF-ABI.md sections 1 to 4.
module Leana.Codegen.SBPF.Tests.ElfTests

open System.Buffers.Binary
open Leana.LLIR
open Leana.Codegen.SBPF
open Xunit

let private u16 (file: byte array) offset = BinaryPrimitives.ReadUInt16LittleEndian(System.ReadOnlySpan(file, offset, 2))
let private u32 (file: byte array) offset = BinaryPrimitives.ReadUInt32LittleEndian(System.ReadOnlySpan(file, offset, 4))
let private u64 (file: byte array) offset = BinaryPrimitives.ReadUInt64LittleEndian(System.ReadOnlySpan(file, offset, 8))

let private exitSlot: byte array = [| 0x95uy; 0uy; 0uy; 0uy; 0uy; 0uy; 0uy; 0uy |]
let private text: byte array = Array.concat [ exitSlot; exitSlot; exitSlot ]

[<Theory>]
[<InlineData(0, 1)>]
[<InlineData(16, 2)>]
let ``the file header holds the canonical values`` (rodataBytes: int, segments: int) =
    let file = Elf.write (Array.zeroCreate rodataBytes) text 2

    let expectedIdentification: byte array =
        [| 0x7Fuy; 0x45uy; 0x4Cuy; 0x46uy; 2uy; 1uy; 1uy; 0uy; 0uy; 0uy; 0uy; 0uy; 0uy; 0uy; 0uy; 0uy |]

    Assert.Equal<byte array>(expectedIdentification, file[0..15])
    Assert.Equal(3us, u16 file 0x10)
    Assert.Equal(247us, u16 file 0x12)
    Assert.Equal(1u, u32 file 0x14)
    Assert.Equal(0x1_0000_0010UL, u64 file 0x18)
    Assert.Equal(64UL, u64 file 0x20)
    Assert.Equal(0UL, u64 file 0x28)
    Assert.Equal(3u, u32 file 0x30)
    Assert.Equal(64us, u16 file 0x34)
    Assert.Equal(56us, u16 file 0x36)
    Assert.Equal(uint16 segments, u16 file 0x38)
    Assert.Equal<byte array>(Array.zeroCreate 6, file[0x3A..0x3F])

let private checkSegment (file: byte array) start flags address offset size =
    Assert.Equal(1u, u32 file start)
    Assert.Equal(flags, u32 file (start + 4))
    Assert.Equal(offset, u64 file (start + 8))
    Assert.Equal(address, u64 file (start + 16))
    Assert.Equal(address, u64 file (start + 24))
    Assert.Equal(size, u64 file (start + 32))
    Assert.Equal(size, u64 file (start + 40))
    Assert.Equal(8UL, u64 file (start + 48))

[<Fact>]
let ``a one-segment file is header, text header, text`` () =
    let file = Elf.write [||] text 0
    checkSegment file 64 1u 0x1_0000_0000UL 0x78UL 24UL
    Assert.Equal(0x78 + 24, file.Length)
    Assert.Equal<byte array>(text, file[0x78..])

[<Fact>]
let ``a two-segment file is header, both segment headers, rodata, text`` () =
    let rodata = Array.init 16 (fun index -> if index < 8 then 0uy else byte index)
    let file = Elf.write rodata text 0
    checkSegment file 64 4u 0UL 0xB0UL 16UL
    checkSegment file 120 1u 0x1_0000_0000UL 0xC0UL 24UL
    Assert.Equal(0xC0 + 24, file.Length)
    Assert.Equal<byte array>(rodata, file[0xB0..0xBF])
    Assert.Equal<byte array>(text, file[0xC0..])

[<Fact>]
let ``syscall hashes match the two reference encodings`` () =
    let encoded name =
        { Opcode = Isa.Call
          Destination = 0uy
          Source = Isa.SyscallSource
          Offset = 0s
          Immediate = int32 (Murmur3.hash name) }
        |> Isa.encode
        |> LittleEndian.bytes64

    Assert.Equal<byte array>([| 0x85uy; 0uy; 0uy; 0uy; 0x11uy; 0x1Auy; 0xFCuy; 0xB6uy |], encoded "abort")
    Assert.Equal<byte array>([| 0x85uy; 0uy; 0uy; 0uy; 0xBDuy; 0x59uy; 0x75uy; 0x20uy |], encoded "sol_log_")

[<Fact>]
let ``the eighteen syscall hashes are distinct`` () =
    let hashes = Syscalls.all |> List.map (Syscalls.name >> Murmur3.hash)
    Assert.Equal(18, hashes |> List.distinct |> List.length)

let private symbol offset (bytes: byte list) : RodataSymbol =
    { Id = RodataId 0
      Name = "k"
      Offset = offset
      Align = 1u
      Bytes = bytes }

[<Fact>]
let ``the backend itself refuses constants at addresses 0 to 7`` () =
    for offset in 0u .. 7u do
        match SbpfCompiler.rodataBytes [ symbol offset [ 1uy ] ] with
        | Error error -> Assert.Equal(RodataInNullGuard offset, error)
        | Ok _ -> Assert.Fail $"offset {offset} was accepted"

[<Fact>]
let ``rodata has a zero guard and zero tail padding`` () =
    match SbpfCompiler.rodataBytes [ symbol 8u [ 1uy; 2uy; 3uy ] ] with
    | Ok bytes ->
        let expected = Array.concat [ Array.zeroCreate 8; [| 1uy; 2uy; 3uy |]; Array.zeroCreate 5 ]
        Assert.Equal<byte array>(expected, bytes)
    | Error error -> Assert.Fail $"{error}"
