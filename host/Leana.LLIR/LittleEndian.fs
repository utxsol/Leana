namespace Leana.LLIR

open System.Buffers.Binary

/// Little-endian integers, the byte order of both targets and of their object files.
module LittleEndian =

    let bytes16 (value: uint16) : byte array =
        let buffer = Array.zeroCreate<byte> sizeof<uint16>
        BinaryPrimitives.WriteUInt16LittleEndian(buffer, value)
        buffer

    let bytes32 (value: uint32) : byte array =
        let buffer = Array.zeroCreate<byte> sizeof<uint32>
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, value)
        buffer

    let bytes64 (value: uint64) : byte array =
        let buffer = Array.zeroCreate<byte> sizeof<uint64>
        BinaryPrimitives.WriteUInt64LittleEndian(buffer, value)
        buffer
