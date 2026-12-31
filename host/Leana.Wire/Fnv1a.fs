namespace Leana.Wire

/// The 32-bit FNV-1a digest stored in Word 3 of every Arena node.
module Fnv1a =

    [<Literal>]
    let private OffsetBasis = 0x811C9DC5u

    [<Literal>]
    let private Prime = 0x01000193u

    let private addByte (digest: uint32) (value: uint32) : uint32 = (digest ^^^ value) * Prime

    let private addWord (digest: uint32) (word: uint32) : uint32 =
        let first = addByte digest (word &&& 0xFFu)
        let second = addByte first ((word >>> 8) &&& 0xFFu)
        let third = addByte second ((word >>> 16) &&& 0xFFu)
        addByte third (word >>> 24)

    /// Digest of the 12 little-endian bytes of (Word 0, Word 1, Word 2).
    let hashNode (word0: uint32) (word1: uint32) (word2: uint32) : uint32 =
        addWord (addWord (addWord OffsetBasis word0) word1) word2
