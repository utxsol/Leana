namespace Leana.Wire

open System
open System.Buffers.Binary

/// Conversion between little-endian bytes and 32-bit words, independent of host byte order.
module Words =

    /// Writes as many leading whole words as `target` has room for.
    let copyTo (words: uint32[]) (target: Span<byte>) : unit =
        let count = min words.Length (target.Length / Layout.WordBytes)

        for index in 0 .. count - 1 do
            BinaryPrimitives.WriteUInt32LittleEndian(target.Slice(index * Layout.WordBytes), words[index])

    let toBytes (words: uint32[]) : byte[] =
        let bytes = Array.zeroCreate (words.Length * Layout.WordBytes)
        copyTo words (bytes.AsSpan())
        bytes

    /// Reads every whole word. The caller has already checked that the length is a multiple of four.
    let ofBytes (bytes: ReadOnlySpan<byte>) : uint32[] =
        let words = Array.zeroCreate (bytes.Length / Layout.WordBytes)

        for index in 0 .. words.Length - 1 do
            words[index] <- BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(index * Layout.WordBytes))

        words
