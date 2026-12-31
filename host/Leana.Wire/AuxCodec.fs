namespace Leana.Wire

/// Section 2: back-to-back self-describing records.
module internal AuxCodec =

    let private low (value: uint64) : uint32 = uint32 value

    let private high (value: uint64) : uint32 = uint32 (value >>> 32)

    let private join (lowWord: uint32) (highWord: uint32) : uint64 =
        uint64 lowWord ||| (uint64 highWord <<< 32)

    let private termIds (terms: TermId[]) : uint32[] =
        terms |> Array.map (fun (TermId id) -> id)

    let private payloadOf (record: AuxRecord) : struct (uint16 * uint32[]) =
        match record with
        | Bv64Literal value -> AuxKind.Bv64Literal, [| low value; high value |]
        | InductiveDescriptor(inductiveId, arms) ->
            AuxKind.InductiveDescriptor, Array.append [| inductiveId; uint32 arms.Length |] (termIds arms)
        | Region region ->
            AuxKind.SbpfRegion,
            [| low region.BaseVaddr
               high region.BaseVaddr
               region.ByteLength
               region.Permissions |]
        | SbpfLowering map ->
            AuxKind.SbpfLowerMap,
            [| map.EntrypointPc
               map.MaxCuClaim
               map.StackBytesClaim
               map.RegionTableOffset |]
        | X64Lowering map ->
            AuxKind.X64LowerMap, [| map.TextOffset; map.TextLength; map.FrameBytes; map.AbiFlags |]
        | BackEdgeBound bound ->
            let (TermId witness) = bound.Witness
            AuxKind.LoopBound, [| bound.BackEdgePc; bound.HeaderPc; bound.MaxTrips; witness |]
        | RodataData words -> AuxKind.RodataData, words
        | LockstepWitness words -> AuxKind.LockstepWitness, words

    let encode (records: AuxRecord[]) : uint32[] =
        records
        |> Array.collect (fun record ->
            let struct (kind, payload) = payloadOf record
            Array.append [| uint32 kind ||| (uint32 payload.Length <<< 16) |] payload)

    let private tryLowering (kind: uint16) (first, second, third, fourth) : AuxRecord voption =
        match kind with
        | AuxKind.SbpfRegion ->
            Region
                { BaseVaddr = join first second
                  ByteLength = third
                  Permissions = fourth }
            |> ValueSome
        | AuxKind.SbpfLowerMap ->
            SbpfLowering
                { EntrypointPc = first
                  MaxCuClaim = second
                  StackBytesClaim = third
                  RegionTableOffset = fourth }
            |> ValueSome
        | AuxKind.X64LowerMap ->
            X64Lowering
                { TextOffset = first
                  TextLength = second
                  FrameBytes = third
                  AbiFlags = fourth }
            |> ValueSome
        | AuxKind.LoopBound ->
            BackEdgeBound
                { BackEdgePc = first
                  HeaderPc = second
                  MaxTrips = third
                  Witness = TermId fourth }
            |> ValueSome
        | _ -> ValueNone

    let private tryRecord (kind: uint16) (payload: uint32[]) : AuxRecord voption =
        match kind, payload with
        | AuxKind.RodataData, words when words.Length > 0 -> ValueSome(RodataData words)
        | AuxKind.LockstepWitness, words when words.Length > 0 -> ValueSome(LockstepWitness words)
        | AuxKind.InductiveDescriptor, words when words.Length >= 2 && uint32 (words.Length - 2) = words[1] ->
            ValueSome(InductiveDescriptor(words[0], Array.map TermId words[2..]))
        | AuxKind.Bv64Literal, [| lowWord; highWord |] -> ValueSome(Bv64Literal(join lowWord highWord))
        | _, [| first; second; third; fourth |] -> tryLowering kind (first, second, third, fourth)
        | _ -> ValueNone

    /// The feature flag that must be on before a record of this kind may appear.
    let private requiredFlag (kind: uint16) : uint32 =
        match kind with
        | AuxKind.X64LowerMap -> FeatureFlag.HasX64Metadata
        | AuxKind.LoopBound
        | AuxKind.RodataData
        | AuxKind.LockstepWitness -> FeatureFlag.HasSbpfV3
        | _ -> 0u

    let private readRecord (featureFlags: uint32) (cursor: WordCursor) : Result<AuxRecord, DecodeError> =
        result {
            let malformed = StatusCode.ERR_AUX_MALFORMED_RECORD
            let start = cursor.Fault malformed
            let! header = cursor.TakeWord malformed
            let kind = uint16 header
            let flag = requiredFlag kind
            do! require (featureFlags &&& flag = flag) start
            let! payload = cursor.Take(header >>> 16, malformed)

            return!
                match tryRecord kind payload with
                | ValueSome record -> Ok record
                | ValueNone -> Error start
        }

    let decode (featureFlags: uint32) (words: uint32[]) : Result<AuxRecord[], DecodeError> =
        let cursor = WordCursor(words, AuxPoolSection)
        Decoding.readToEnd cursor (fun _ -> readRecord featureFlags cursor)
