namespace Leana.Wire

/// Why a typed certificate has no canonical byte form.
type EncodeError =
    /// The certificate would break a wire rule; the payload names the rule.
    | NotCanonical of DecodeError
    /// A field holds a value wider than its place on the wire, such as a `VarId` of 2^31 or more.
    | FieldOverflow
    /// The section is longer than its ceiling.
    | SectionTooLarge of WireSection

/// The canonical `.kcert` v1.0 encoder and strict decoder.
///
/// The decoder rejects bytes that break a rule a record or the header can show on its own. Rules
/// that relate records to each other (acyclicity, aux offsets, literal width, clause order, RUP/RAT)
/// belong to the kernel and are not repeated here. Decoding is never evidence that a certificate
/// verifies.
module CertificateCodec =

    let private featureFlags (certificate: Certificate) : uint32 =
        let lrat =
            if Array.isEmpty certificate.Obligations then
                0u
            else
                FeatureFlag.HasLrat

        let sbpf =
            match certificate.Sbpf with
            | ValueSome _ -> FeatureFlag.HasSbpfV3
            | ValueNone -> 0u

        let strict =
            match certificate.QttMode with
            | LinearStrict -> FeatureFlag.LinearQttStrict
            | Standard -> 0u

        let x64 =
            match certificate.X64Metadata with
            | Declared -> FeatureFlag.HasX64Metadata
            | Absent -> 0u

        lrat ||| sbpf ||| strict ||| x64

    let private checkCeilings (sections: Sections) : Result<unit, EncodeError> =
        [ ArenaSection, sections.Arena.Length, Layout.MaxNodeCount * Layout.NodeWords
          AuxPoolSection, sections.AuxPool.Length, Layout.MaxAuxPoolWords
          LratSection, sections.Lrat.Length, Layout.MaxLratWords
          SbpfSection, sections.Sbpf.Length, Layout.MaxSbpfWords ]
        |> List.tryFind (fun (_, length, ceiling) -> length > ceiling)
        |> function
            | Some(section, _, _) -> Error(SectionTooLarge section)
            | None -> Ok()

    let private checkRoot (header: uint32[]) : Result<unit, DecodeError> =
        require
            (header[HeaderIndex.RootTheoremId] < header[HeaderIndex.NodeCount])
            { Status = StatusCode.ERR_ARENA_EMPTY_OR_BAD_ROOT
              Section = HeaderSection
              WordOffset = HeaderIndex.RootTheoremId }

    /// Reads bytes in kernel stage order. Total: every input gives `Ok` or `Error`.
    let decode (bytes: byte[]) : Result<Certificate, DecodeError> =
        result {
            let! container = Framing.split bytes
            let header = container.HeaderWords
            let flags = header[HeaderIndex.FeatureFlags]
            let! auxPool = AuxCodec.decode flags container.Sections.AuxPool
            do! checkRoot header
            let! nodes = ArenaCodec.decode flags container.Sections.Arena
            let! obligations = LratCodec.decode container.Sections.Lrat
            let! sbpf = SbpfCodec.decode container.Sections.Sbpf

            return
                { MinorVersion = uint16 (header[HeaderIndex.Version] >>> 16)
                  QttMode =
                    if flags &&& FeatureFlag.LinearQttStrict = 0u then
                        Standard
                    else
                        LinearStrict
                  X64Metadata =
                    if flags &&& FeatureFlag.HasX64Metadata = 0u then
                        Absent
                    else
                        Declared
                  RootTheorem = TermId header[HeaderIndex.RootTheoremId]
                  Nodes = nodes
                  AuxPool = auxPool
                  Obligations = obligations
                  Sbpf = sbpf }
        }

    /// Decodes Section 3 words on their own, with the record rules `decode` applies to that section.
    let decodeObligations (words: uint32[]) : Result<Obligation[], DecodeError> = LratCodec.decode words

    let private confirm (certificate: Certificate) (bytes: byte[]) : Result<byte[], EncodeError> =
        match decode bytes with
        | Ok decoded when decoded = certificate -> Ok bytes
        | Ok _ -> Error FieldOverflow
        | Error error -> Error(NotCanonical error)

    /// Returns bytes only when they decode back to exactly the same certificate.
    let encode (certificate: Certificate) : Result<byte[], EncodeError> =
        let (TermId root) = certificate.RootTheorem

        let sections =
            { Arena = ArenaCodec.encode certificate.Nodes
              AuxPool = AuxCodec.encode certificate.AuxPool
              Lrat = LratCodec.encode certificate.Obligations
              Sbpf = SbpfCodec.encode certificate.Sbpf }

        let choice =
            { MinorVersion = certificate.MinorVersion
              FeatureFlags = featureFlags certificate
              RootTheoremId = root }

        checkCeilings sections
        |> Result.bind (fun () -> Container.seal choice sections |> Container.toBytes |> confirm certificate)
