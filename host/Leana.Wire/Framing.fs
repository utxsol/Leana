namespace Leana.Wire

open System
open System.Security.Cryptography

/// Splits bytes into header and sections after every Stage 1 rule holds, in Stage 1 order.
module Framing =

    let private fault (status: StatusCode) (wordOffset: int) : DecodeError =
        { Status = status
          Section = HeaderSection
          WordOffset = wordOffset }

    let private checkIdentity (header: uint32[]) : Result<unit, DecodeError> =
        result {
            do! require (header[HeaderIndex.Magic] = Layout.Magic) (fault StatusCode.ERR_HDR_BAD_MAGIC HeaderIndex.Magic)

            do!
                require
                    (uint16 header[HeaderIndex.Version] = Layout.MajorVersion)
                    (fault StatusCode.ERR_HDR_UNSUPPORTED_VERSION HeaderIndex.Version)

            do!
                require
                    (header[HeaderIndex.FeatureFlags] &&& FeatureFlag.Reserved = 0u)
                    (fault StatusCode.ERR_HDR_RESERVED_BITS HeaderIndex.FeatureFlags)
        }

    let private checkCeilings (header: uint32[]) : Result<unit, DecodeError> =
        [ HeaderIndex.NodeCount, Layout.MaxNodeCount
          HeaderIndex.AuxPoolWords, Layout.MaxAuxPoolWords
          HeaderIndex.LratWordCount, Layout.MaxLratWords
          HeaderIndex.SbpfWordCount, Layout.MaxSbpfWords ]
        |> List.tryFind (fun (field, ceiling) -> header[field] > uint32 ceiling)
        |> function
            | Some(field, _) -> Error(fault StatusCode.ERR_HDR_CAPACITY_EXCEEDED field)
            | None -> Ok()

    /// Section lengths in words. Exact after `checkCeilings`, so the sum fits an `int`.
    let private sectionLengths (header: uint32[]) : int list =
        [ int header[HeaderIndex.NodeCount] * Layout.NodeWords
          int header[HeaderIndex.AuxPoolWords]
          int header[HeaderIndex.LratWordCount]
          int header[HeaderIndex.SbpfWordCount] ]

    let private checkFlags (header: uint32[]) : Result<unit, DecodeError> =
        let flags = header[HeaderIndex.FeatureFlags]
        let isSet flag = flags &&& flag <> 0u
        let lratWords = header[HeaderIndex.LratWordCount]
        let sbpfWords = header[HeaderIndex.SbpfWordCount]

        let sbpfAgrees =
            if isSet FeatureFlag.HasSbpfV3 then
                sbpfWords >= uint32 Layout.SbpfSubheaderWords && isSet FeatureFlag.LinearQttStrict
            else
                sbpfWords = 0u

        require
            (isSet FeatureFlag.HasLrat = (lratWords > 0u) && sbpfAgrees)
            (fault StatusCode.ERR_HDR_FLAG_SECTION_CONFLICT HeaderIndex.FeatureFlags)

    let private checkDigest (header: uint32[]) (payload: ReadOnlyMemory<byte>) : Result<unit, DecodeError> =
        let expected = Words.toBytes (Array.skip HeaderIndex.PayloadSha256 header)
        let actual = SHA256.HashData payload.Span
        require (expected = actual) (fault StatusCode.ERR_HDR_SHA256_MISMATCH HeaderIndex.PayloadSha256)

    let private splitPayload (lengths: int list) (payload: ReadOnlyMemory<byte>) : uint32[] list =
        let starts = List.scan (+) 0 lengths

        List.zip (List.take lengths.Length starts) lengths
        |> List.map (fun (start, length) ->
            Words.ofBytes (payload.Slice(start * Layout.WordBytes, length * Layout.WordBytes).Span))

    let private toSections (lengths: int list) (payload: ReadOnlyMemory<byte>) : Sections =
        let words = splitPayload lengths payload

        { Arena = words[0]
          AuxPool = words[1]
          Lrat = words[2]
          Sbpf = words[3] }

    let split (bytes: byte[]) : Result<Container, DecodeError> =
        result {
            do! require (bytes.Length >= Layout.HeaderBytes) (fault StatusCode.ERR_HDR_TRUNCATED 0)
            let header = Words.ofBytes (ReadOnlySpan(bytes, 0, Layout.HeaderBytes))
            do! checkIdentity header
            do! checkCeilings header
            let lengths = sectionLengths header
            let expectedBytes = Layout.HeaderBytes + List.sum lengths * Layout.WordBytes

            do!
                require
                    (bytes.Length = expectedBytes)
                    (fault StatusCode.ERR_HDR_LENGTH_MISMATCH (bytes.Length / Layout.WordBytes))

            do! checkFlags header
            let payload = ReadOnlyMemory(bytes, Layout.HeaderBytes, bytes.Length - Layout.HeaderBytes)
            do! checkDigest header payload

            return
                { HeaderWords = header
                  Sections = toSections lengths payload }
        }
