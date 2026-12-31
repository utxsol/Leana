namespace Leana.Codegen.SBPF

open System.Buffers.Binary
open System.Numerics
open System.Text

/// Murmur3 (32-bit, seed 0), which SIMD-0178 uses to name syscalls.
module Murmur3 =

    [<Literal>]
    let private C1 = 0xcc9e2d51u

    [<Literal>]
    let private C2 = 0x1b873593u

    let private scramble (word: uint32) : uint32 =
        BitOperations.RotateLeft(word * C1, 15) * C2

    let private mixWord (hash: uint32) (word: uint32) : uint32 =
        BitOperations.RotateLeft(hash ^^^ scramble word, 13) * 5u + 0xe6546b64u

    let private finish (hash: uint32) : uint32 =
        let hash = (hash ^^^ (hash >>> 16)) * 0x85ebca6bu
        let hash = (hash ^^^ (hash >>> 13)) * 0xc2b2ae35u
        hash ^^^ (hash >>> 16)

    let hash (name: string) : uint32 =
        let bytes = Encoding.ASCII.GetBytes name
        let chunks = Array.chunkBySize sizeof<uint32> bytes

        let mixChunk hash (chunk: byte array) =
            let padded = Array.zeroCreate<byte> sizeof<uint32>
            Array.blit chunk 0 padded 0 chunk.Length
            let word = BinaryPrimitives.ReadUInt32LittleEndian padded
            if chunk.Length = sizeof<uint32> then mixWord hash word else hash ^^^ scramble word

        finish (Array.fold mixChunk 0u chunks ^^^ uint32 bytes.Length)
