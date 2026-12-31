namespace Leana.Corpus

open Leana.Wire

/// Stage 1 faults, 0x0101 to 0x0108.
module FramingFixtures =

    let private onMinimal (fault: Edit) : Recipe = SingleFault(Baselines.minimal, fault)

    let private keepBytes (count: int) : Edit = FileBytes(Array.truncate count)

    let private magic (text: string) : Edit =
        FileBytes(fun bytes -> Array.append (System.Text.Encoding.ASCII.GetBytes text) (Array.skip text.Length bytes))

    let private flipBit (byteIndex: int) (bit: int) : Edit =
        FileBytes(fun bytes -> Array.updateAt byteIndex (bytes[byteIndex] ^^^ (1uy <<< bit)) bytes)

    let private flag (bits: uint32) : Edit = Edit.flags (fun flags -> flags ||| bits)

    let private identity: (string * Recipe) list =
        [ "0101-empty-file", onMinimal (keepBytes 0)
          "0101-one-byte", onMinimal (keepBytes 1)
          "0101-63-bytes", onMinimal (keepBytes (Layout.HeaderBytes - 1))
          "0102-byte-swapped", onMinimal (magic "CANL")
          "0102-lowercase", onMinimal (magic "lnac")
          "0102-bit-flip-in-byte-3", onMinimal (flipBit 3 0)
          "0103-major-0", onMinimal (HeaderWord(HeaderIndex.Version, 0u))
          "0103-major-2", onMinimal (HeaderWord(HeaderIndex.Version, 2u))
          "0103-major-ffff", onMinimal (HeaderWord(HeaderIndex.Version, 0xFFFFu))
          "0104-bit-4", onMinimal (flag 0x00000010u)
          "0104-bit-31", onMinimal (flag 0x80000000u)
          "0104-every-reserved-bit", onMinimal (flag FeatureFlag.Reserved) ]

    let private count (field: int) (value: int) : Recipe =
        onMinimal (HeaderWord(field, uint32 value))

    let private ceilings: (string * Recipe) list =
        [ "0106-node-count", count HeaderIndex.NodeCount (Layout.MaxNodeCount + 1)
          "0106-aux-pool-words", count HeaderIndex.AuxPoolWords (Layout.MaxAuxPoolWords + 1)
          "0106-lrat-word-count", count HeaderIndex.LratWordCount (Layout.MaxLratWords + 1)
          "0106-sbpf-word-count", count HeaderIndex.SbpfWordCount (Layout.MaxSbpfWords + 2)
          // 16 * 0x10000001 wraps to 16, so a 32-bit size sum would match this file exactly.
          "0106-size-sum-wraps", onMinimal (HeaderWord(HeaderIndex.NodeCount, 0x10000001u))
          "0106-node-count-ffffffff", onMinimal (HeaderWord(HeaderIndex.NodeCount, 0xFFFFFFFFu)) ]

    /// A count exactly at its ceiling passes the ceiling check, so the short file fails on size.
    let private atCeiling: (string * Recipe) list =
        [ "0105-node-count-at-ceiling", count HeaderIndex.NodeCount Layout.MaxNodeCount
          "0105-aux-pool-words-at-ceiling", count HeaderIndex.AuxPoolWords Layout.MaxAuxPoolWords
          "0105-lrat-word-count-at-ceiling", count HeaderIndex.LratWordCount Layout.MaxLratWords
          "0105-sbpf-word-count-at-ceiling", count HeaderIndex.SbpfWordCount Layout.MaxSbpfWords ]

    let private size: (string * Recipe) list =
        [ "0105-four-trailing-zero-bytes",
          onMinimal (FileBytes(fun bytes -> Array.append bytes (Array.zeroCreate Layout.WordBytes)))
          "0105-one-trailing-byte", onMinimal (FileBytes(fun bytes -> Array.append bytes [| 0uy |]))
          "0105-one-byte-short", onMinimal (FileBytes(fun bytes -> Array.truncate (bytes.Length - 1) bytes))
          "0105-header-only", onMinimal (keepBytes Layout.HeaderBytes) ]

    let private clear (bits: uint32) : Edit =
        Edit.flags (fun flags -> flags &&& ~~~bits)

    let private onProgram (fault: Edit) : Recipe =
        SingleFault(Baselines.bareProgram, fault)

    let private conflicts: (string * Recipe) list =
        [ "0107-lrat-words-without-flag", onMinimal (Edit.lrat [ 0u; 1u; 0u; 0u ])
          "0107-lrat-flag-without-words", onMinimal (flag FeatureFlag.HasLrat)
          "0107-sbpf-words-without-flag", onProgram (clear FeatureFlag.HasSbpfV3)
          "0107-sbpf-flag-without-words", onProgram (Edit.sbpf (fun _ -> [||]))
          "0107-sbpf-six-words", onProgram (Edit.sbpf (Array.truncate 6))
          "0107-sbpf-seven-words", onProgram (Edit.sbpf (Array.truncate 7))
          "0107-sbpf-without-strict-qtt", onProgram (clear FeatureFlag.LinearQttStrict) ]

    let private zeroDigest: Edit =
        FileBytes(fun bytes ->
            bytes
            |> Array.mapi (fun index value ->
                if index >= Layout.HeaderBytes / 2 && index < Layout.HeaderBytes then
                    0uy
                else
                    value))

    let private digest: (string * Recipe) list =
        let lastByte = (Draft.build Baselines.spareLiteral []).Length - 1

        [ "0108-bit-flip-in-last-payload-word", SingleFault(Baselines.spareLiteral, flipBit lastByte 0)
          "0108-zero-digest", onMinimal zeroDigest
          "0108-bit-flip-in-first-digest-byte", onMinimal (flipBit (Layout.HeaderBytes / 2) 0)
          "0108-bit-flip-in-last-digest-byte", onMinimal (flipBit (Layout.HeaderBytes - 1) 7) ]

    let all: (string * Recipe) list =
        identity @ size @ atCeiling @ ceilings @ conflicts @ digest
