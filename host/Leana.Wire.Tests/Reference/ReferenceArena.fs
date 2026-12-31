namespace Leana.Reference

/// Stages 2 and 3.
module internal ReferenceArena =

    /// Kind and payload of the record whose header is at the key.
    type private AuxIndex = Map<uint32, uint32 * uint32[]>

    let private isWellFormed (file: Framed) (kind: uint32) (payload: uint32[]) : bool =
        match kind with
        | 1u -> payload.Length = 2
        | 2u -> payload.Length >= 2 && uint64 payload.Length = 2UL + uint64 payload[1]
        | 3u
        | 4u -> payload.Length = 4
        | 5u -> file.HasX64 && payload.Length = 4
        | 6u -> file.HasSbpf && payload.Length = 4
        | 7u
        | 8u -> file.HasSbpf && payload.Length >= 1
        | _ -> false

    let private walkAux (file: Framed) : Result<AuxIndex, uint32> =
        let rec walk (index: AuxIndex) (offset: int) =
            if offset = file.Aux.Length then
                Ok index
            else
                let header = file.Aux[offset]
                let next = offset + 1 + int (header >>> 16)

                if next > file.Aux.Length then
                    Error 0x0206u
                else
                    let kind = header &&& 0xFFFFu
                    let payload = file.Aux[offset + 1 .. next - 1]

                    if isWellFormed file kind payload then
                        walk (Map.add (uint32 offset) (kind, payload) index) next
                    else
                        Error 0x0206u

        walk Map.empty 0

    let private isKnownTag (file: Framed) (tag: uint32) : bool =
        match tag with
        | 0x0Cu -> file.HasLrat
        | 0x0Du -> file.HasSbpf
        | _ -> tag >= 0x01u && tag <= 0x0Bu

    /// Whether the table in section 3 fixes aux16, payload_a and payload_b at 0.
    let private fixedZero (tag: uint32) : bool * bool * bool =
        match tag with
        | 0x01u
        | 0x02u -> true, false, true
        | 0x07u -> false, true, true
        | 0x08u -> false, false, true
        | 0x09u
        | 0x0Au
        | 0x0Bu -> false, false, false
        | _ -> true, false, false

    let private reservedIsClear (tag: uint32) (node: uint32[]) : bool =
        let multiplicity = (node[0] >>> 8) &&& 7u
        let aux16Fixed, aFixed, bFixed = fixedZero tag

        multiplicity <= 2u
        && (tag <> 0x01u || multiplicity = 0u)
        && (node[0] >>> 13) &&& 7u = 0u
        && (not aux16Fixed || node[0] >>> 16 = 0u)
        && (not aFixed || node[1] = 0u)
        && (not bFixed || node[2] = 0u)

    let private children (tag: uint32) (node: uint32[]) : uint32 list =
        match tag with
        | 0x03u
        | 0x04u
        | 0x05u
        | 0x06u
        | 0x09u -> [ node[1]; node[2] ]
        | 0x0Au -> [ node[2] ]
        | 0x0Bu
        | 0x0Cu
        | 0x0Du -> [ node[1] ]
        | _ -> []

    let private fnv1a (node: uint32[]) : uint32 =
        seq {
            for word in node[0..2] do
                for shift in [ 0; 8; 16; 24 ] do
                    (word >>> shift) &&& 0xFFu
        }
        |> Seq.fold (fun digest value -> (digest ^^^ value) * 0x01000193u) 0x811C9DC5u

    /// The aux offset a node holds and the record kind it must name.
    let private auxReference (tag: uint32) (node: uint32[]) : (uint32 * uint32) option =
        match tag with
        | 0x08u -> Some(node[1], 1u)
        | 0x0Bu -> Some(node[2], 2u)
        | 0x0Du -> Some(node[2], 4u)
        | _ -> None

    let private checkCanonical (width: uint32) (payload: uint32[]) : Result<unit, uint32> =
        let value = uint64 payload[0] + (uint64 payload[1] <<< 32)
        failUnless (width < 1u || width > 63u || value < (1UL <<< int width)) 0x0208u

    let private checkAuxReference (index: AuxIndex) (position: uint32) (tag: uint32) (node: uint32[]) =
        match auxReference tag node with
        | None -> Ok()
        | Some(offset, wanted) ->
            match Map.tryFind offset index with
            | Some(kind, payload) when kind = wanted ->
                match tag with
                | 0x08u -> checkCanonical (node[0] >>> 16) payload
                | 0x0Bu -> failUnless (payload[2..] |> Array.forall (fun arm -> arm < position)) 0x0204u
                | _ -> Ok()
            | _ -> Error 0x0207u

    let private checkNode (file: Framed) (index: AuxIndex) (position: int, node: uint32[]) : Result<unit, uint32> =
        let tag = node[0] &&& 0xFFu

        check {
            do! failUnless (isKnownTag file tag) 0x0202u
            do! failUnless (reservedIsClear tag node) 0x0203u
            do! failUnless (children tag node |> List.forall (fun child -> child < uint32 position)) 0x0204u
            do! failUnless (fnv1a node = node[3]) 0x0205u
            return! checkAuxReference index (uint32 position) tag node
        }

    let run (file: Framed) : Result<unit, uint32> =
        check {
            let! index = walkAux file
            do! failUnless (file.Root < uint32 file.Nodes.Length) 0x0201u
            return! Seq.indexed file.Nodes |> forEach (checkNode file index)
        }
