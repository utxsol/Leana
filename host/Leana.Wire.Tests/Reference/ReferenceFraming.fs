namespace Leana.Reference

open System
open System.Security.Cryptography

// This folder is a test oracle for the corpus, written from `.kcert.md` sections 2 to 5 and 8.
// It is slow, unverified and never shipped. It uses no Leana.Wire code, so that a mistake there
// cannot hide a wrong expected code. A returned `Error` holds the status code.

/// Whether the harness gave the kernel all the scratch space it asked for.
type ScratchSupply =
    | Sufficient
    | OneWordShort

type internal CheckBuilder() =
    member _.Bind(check: Result<'a, uint32>, next: 'a -> Result<'b, uint32>) : Result<'b, uint32> =
        Result.bind next check

    member _.Return(value: 'a) : Result<'a, uint32> = Ok value
    member _.ReturnFrom(check: Result<'a, uint32>) : Result<'a, uint32> = check

[<AutoOpen>]
module internal Checks =

    let check = CheckBuilder()

    let failUnless (condition: bool) (code: uint32) : Result<unit, uint32> =
        if condition then Ok() else Error code

    /// Runs the check on each item in order and stops at the first failure.
    let forEach (item: 'a -> Result<unit, uint32>) (items: 'a seq) : Result<unit, uint32> =
        items
        |> Seq.map item
        |> Seq.tryFind Result.isError
        |> Option.defaultValue (Ok())

/// A file that passed Stage 1.
type internal Framed =
    { HasLrat: bool
      HasSbpf: bool
      HasX64: bool
      Root: uint32
      Nodes: uint32[][]
      Aux: uint32[]
      Lrat: uint32[] }

/// Stage 1.
module internal ReferenceFraming =

    let private wordAt (bytes: byte[]) (offset: int) : uint32 =
        uint32 bytes[offset]
        ||| (uint32 bytes[offset + 1] <<< 8)
        ||| (uint32 bytes[offset + 2] <<< 16)
        ||| (uint32 bytes[offset + 3] <<< 24)

    let private checkIdentity (bytes: byte[]) (flags: uint32) : Result<unit, uint32> =
        check {
            do! failUnless (bytes[0..3] = "LNAC"B) 0x0102u
            do! failUnless (bytes[4] = 1uy && bytes[5] = 0uy) 0x0103u
            do! failUnless (flags < 16u) 0x0104u
        }

    let private checkSizes (scratch: ScratchSupply) (length: int) (nodes, aux, lrat, sbpf) : Result<unit, uint32> =
        check {
            do! failUnless (nodes <= 1048576UL) 0x0106u
            do! failUnless (aux <= 2097152UL) 0x0106u
            do! failUnless (lrat <= 4194304UL) 0x0106u
            do! failUnless (sbpf <= 262144UL) 0x0106u
            do! failUnless (scratch = Sufficient) 0x0106u
            do! failUnless (uint64 length = 64UL + nodes * 16UL + (aux + lrat + sbpf) * 4UL) 0x0105u
        }

    let private checkFlags (flags: uint32) (lrat: uint64) (sbpf: uint64) : Result<unit, uint32> =
        let isSet bit = flags &&& bit <> 0u

        check {
            do! failUnless (if isSet 1u then lrat > 0UL else lrat = 0UL) 0x0107u
            do! failUnless (if isSet 2u then sbpf >= 8UL else sbpf = 0UL) 0x0107u
            do! failUnless (not (isSet 2u) || isSet 4u) 0x0107u
        }

    let private wordsFrom (bytes: byte[]) (start: int) (count: int) : uint32[] =
        Array.init count (fun index -> wordAt bytes (start + 4 * index))

    let run (scratch: ScratchSupply) (bytes: byte[]) : Result<Framed, uint32> =
        check {
            do! failUnless (bytes.Length >= 64) 0x0101u
            let flags = wordAt bytes 0x08
            do! checkIdentity bytes flags
            let count offset = uint64 (wordAt bytes offset)
            let counts = count 0x10, count 0x14, count 0x18, count 0x1C
            let nodes, aux, lrat, sbpf = counts
            do! checkSizes scratch bytes.Length counts
            do! checkFlags flags lrat sbpf
            let digest = SHA256.HashData(ReadOnlySpan(bytes, 64, bytes.Length - 64))
            do! failUnless (digest = bytes[0x20..0x3F]) 0x0108u
            let auxStart = 64 + 16 * int nodes

            return
                { HasLrat = flags &&& 1u <> 0u
                  HasSbpf = flags &&& 2u <> 0u
                  HasX64 = flags &&& 8u <> 0u
                  Root = wordAt bytes 0x0C
                  Nodes = Array.init (int nodes) (fun index -> wordsFrom bytes (64 + 16 * index) 4)
                  Aux = wordsFrom bytes auxStart (int aux)
                  Lrat = wordsFrom bytes (auxStart + 4 * int aux) (int lrat) }
        }
