namespace Leana.Corpus

open Leana.Wire

/// A certificate before hashing and framing.
type Draft =
    { Choice: HeaderChoice
      Sections: Sections }

/// One deliberate change, applied at the point where it survives the later build steps.
type Edit =
    /// Changes flags or section words. Every hash32, the counts and the digest are recomputed after it.
    | Structure of (Draft -> Draft)
    /// Changes Arena words after hash32 is filled in. Only the counts and the digest are recomputed.
    | AfterHashing of (uint32[] -> uint32[])
    /// Overwrites one header word of the finished file.
    | HeaderWord of index: int * value: uint32
    /// Changes the finished file.
    | FileBytes of (byte[] -> byte[])

/// How a fixture is built.
type Recipe =
    | Valid of Draft
    /// Exactly one change to a certificate that Stages 1 to 4 accept.
    | SingleFault of baseline: Draft * fault: Edit
    /// Two independent faults; the first belongs to the earlier check.
    | Precedence of baseline: Draft * earlier: Edit * later: Edit

module Draft =

    let private rehash (arena: uint32[]) : uint32[] =
        arena
        |> Array.chunkBySize Layout.NodeWords
        |> Array.collect (fun node -> [| node[0]; node[1]; node[2]; Fnv1a.hashNode node[0] node[1] node[2] |])

    let private applyStructure (draft: Draft) (edit: Edit) : Draft =
        match edit with
        | Structure change -> change draft
        | AfterHashing _
        | HeaderWord _
        | FileBytes _ -> draft

    let private applyAfterHashing (arena: uint32[]) (edit: Edit) : uint32[] =
        match edit with
        | AfterHashing change -> change arena
        | Structure _
        | HeaderWord _
        | FileBytes _ -> arena

    let private applyHeaderWord (header: uint32[]) (edit: Edit) : uint32[] =
        match edit with
        | HeaderWord(index, value) -> Array.updateAt index value header
        | Structure _
        | AfterHashing _
        | FileBytes _ -> header

    let private applyFileBytes (bytes: byte[]) (edit: Edit) : byte[] =
        match edit with
        | FileBytes change -> change bytes
        | Structure _
        | AfterHashing _
        | HeaderWord _ -> bytes

    let build (draft: Draft) (edits: Edit list) : byte[] =
        let structured = List.fold applyStructure draft edits
        let arena = List.fold applyAfterHashing (rehash structured.Sections.Arena) edits

        let sealed' =
            Container.seal
                structured.Choice
                { structured.Sections with
                    Arena = arena }

        let framed =
            { sealed' with
                HeaderWords = List.fold applyHeaderWord sealed'.HeaderWords edits }

        List.fold applyFileBytes (Container.toBytes framed) edits

    /// Opens a typed certificate for word-level edits. A baseline that has no canonical encoding is a
    /// mistake in this generator, so it stops the run.
    let ofCertificate (certificate: Certificate) : Draft =
        let container =
            CertificateCodec.encode certificate
            |> Result.map Framing.split

        match container with
        | Ok(Ok container) ->
            { Choice =
                { MinorVersion = certificate.MinorVersion
                  FeatureFlags = container.HeaderWords[HeaderIndex.FeatureFlags]
                  RootTheoremId = container.HeaderWords[HeaderIndex.RootTheoremId] }
              Sections = container.Sections }
        | Ok(Error error) -> failwith $"baseline does not decode: {error}"
        | Error error -> failwith $"baseline does not encode: {error}"

/// Word-level edits used by the fixture lists.
module Edit =

    let sections (change: Sections -> Sections) : Edit =
        Structure(fun draft ->
            { draft with
                Sections = change draft.Sections })

    let flags (change: uint32 -> uint32) : Edit =
        Structure(fun draft ->
            { draft with
                Choice.FeatureFlags = change draft.Choice.FeatureFlags })

    /// Changes one word (0 to 2) of an Arena node.
    let nodeWord (node: int) (word: int) (change: uint32 -> uint32) : Edit =
        let index = node * Layout.NodeWords + word

        sections (fun sections ->
            { sections with
                Arena = Array.updateAt index (change sections.Arena[index]) sections.Arena })

    let appendAux (words: uint32 list) : Edit =
        sections (fun sections ->
            { sections with
                AuxPool = Array.append sections.AuxPool (Array.ofList words) })

    let auxWord (index: int) (value: uint32) : Edit =
        sections (fun sections ->
            { sections with
                AuxPool = Array.updateAt index value sections.AuxPool })

    let lrat (words: uint32 list) : Edit =
        sections (fun sections -> { sections with Lrat = Array.ofList words })

    let lratWord (index: int) (value: uint32) : Edit =
        sections (fun sections ->
            { sections with
                Lrat = Array.updateAt index value sections.Lrat })

    let sbpf (change: uint32[] -> uint32[]) : Edit =
        sections (fun sections -> { sections with Sbpf = change sections.Sbpf })
