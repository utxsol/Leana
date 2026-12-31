namespace Leana.Codegen.SBPF

open Leana.LLIR.LittleEndian

/// The canonical SIMD-0189 file (docs/LELF-ABI.md sections 1 to 3): header, one or two program
/// headers, `.rodata` if there is any, `.text`, and nothing else.
module Elf =

    [<Literal>]
    let HeaderBytes = 64

    [<Literal>]
    let ProgramHeaderBytes = 56

    [<Literal>]
    let SbpfVersion = 3u

    [<Literal>]
    let MachineBpf = 247us

    [<Literal>]
    let private TypeShared = 3us

    [<Literal>]
    let private CurrentVersion = 1u

    [<Literal>]
    let private SegmentLoad = 1u

    [<Literal>]
    let private FlagExecute = 1u

    [<Literal>]
    let private FlagRead = 4u

    [<Literal>]
    let private SegmentAlign = 8UL

    [<Literal>]
    let RodataAddress = 0UL

    [<Literal>]
    let TextAddress = 0x1_0000_0000UL

    let private identification: byte array =
        [| 0x7fuy; byte 'E'; byte 'L'; byte 'F'; 2uy; 1uy; 1uy; 0uy; 0uy; 0uy; 0uy; 0uy; 0uy; 0uy; 0uy; 0uy |]

    let private fileHeader (programHeaders: int) (entryPc: int) : byte array =
        Array.concat
            [ identification
              bytes16 TypeShared
              bytes16 MachineBpf
              bytes32 CurrentVersion
              bytes64 (TextAddress + uint64 (entryPc * Isa.SlotBytes))
              bytes64 (uint64 HeaderBytes)
              bytes64 0UL // e_shoff
              bytes32 SbpfVersion
              bytes16 (uint16 HeaderBytes)
              bytes16 (uint16 ProgramHeaderBytes)
              bytes16 (uint16 programHeaders)
              Array.concat (Array.replicate 3 (bytes16 0us)) ] // no section headers

    let private programHeader (flags: uint32) (address: uint64) (offset: int) (size: int) : byte array =
        Array.concat
            [ bytes32 SegmentLoad
              bytes32 flags
              bytes64 (uint64 offset)
              bytes64 address
              bytes64 address
              bytes64 (uint64 size)
              bytes64 (uint64 size)
              bytes64 SegmentAlign ]

    /// `rodata` is empty for a one-segment file.
    let write (rodata: byte array) (text: byte array) (entryPc: int) : byte array =
        let count = if Array.isEmpty rodata then 1 else 2
        let first = HeaderBytes + count * ProgramHeaderBytes
        let code = programHeader FlagExecute TextAddress (first + rodata.Length) text.Length

        let headers =
            if Array.isEmpty rodata then
                code
            else
                Array.append (programHeader FlagRead RodataAddress first rodata.Length) code

        Array.concat [ fileHeader count entryPc; headers; rodata; text ]
