namespace Leana.Wire

/// Section 4: the 8-word sub-header and the raw instruction slots.
module internal SbpfCodec =

    let private low (value: uint64) : uint32 = uint32 value

    let private high (value: uint64) : uint32 = uint32 (value >>> 32)

    let private encodeBlock (block: SbpfBlock) : uint32[] =
        let subheader =
            [| Layout.SbpfVersion
               uint32 block.Instructions.Length
               block.EntrypointPc
               block.MaxCuBudget
               block.StackFrameBytes
               block.RodataByteLength
               low block.SyscallMask
               high block.SyscallMask |]

        block.Instructions
        |> Array.collect (fun slot -> [| low slot; high slot |])
        |> Array.append subheader

    let encode (block: SbpfBlock voption) : uint32[] =
        match block with
        | ValueSome present -> encodeBlock present
        | ValueNone -> [||]

    let private toBlock (words: uint32[]) : SbpfBlock =
        let join index =
            uint64 words[index] ||| (uint64 words[index + 1] <<< 32)

        let slotCount = (words.Length - Layout.SbpfSubheaderWords) / 2

        { EntrypointPc = words[2]
          MaxCuBudget = words[3]
          StackFrameBytes = words[4]
          RodataByteLength = words[5]
          SyscallMask = join 6
          Instructions = Array.init slotCount (fun slot -> join (Layout.SbpfSubheaderWords + 2 * slot)) }

    /// Stage 1 has already ensured that a present section has a whole sub-header.
    let decode (words: uint32[]) : Result<SbpfBlock voption, DecodeError> =
        if words.Length = 0 then
            Ok ValueNone
        else
            let slotWords = words.Length - Layout.SbpfSubheaderWords

            let isCanonical =
                words[0] = Layout.SbpfVersion
                && slotWords > 0
                && slotWords % 2 = 0
                && words[1] = uint32 (slotWords / 2)

            if isCanonical then
                Ok(ValueSome(toBlock words))
            else
                Error
                    { Status = StatusCode.ERR_SBPF_BAD_SUBHEADER
                      Section = SbpfSection
                      WordOffset = 0 }
