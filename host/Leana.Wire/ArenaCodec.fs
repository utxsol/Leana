namespace Leana.Wire

/// Section 1: fixed 16-byte nodes.
module internal ArenaCodec =

    [<Struct>]
    type private Fields =
        { Tag: byte
          Aux16: uint16
          PayloadA: uint32
          PayloadB: uint32 }

    let private fields (tag: byte) (aux16: uint16) (payloadA: uint32) (payloadB: uint32) : Fields =
        { Tag = tag
          Aux16 = aux16
          PayloadA = payloadA
          PayloadB = payloadB }

    let private toFields (body: NodeBody) : Fields =
        match body with
        | Universe level -> fields NodeTag.Universe 0us level 0u
        | Var index -> fields NodeTag.Var 0us index 0u
        | Pi(TermId domain, TermId codomain) -> fields NodeTag.Pi 0us domain codomain
        | Lambda(TermId parameterType, TermId body) -> fields NodeTag.Lambda 0us parameterType body
        | App(TermId func, TermId argument) -> fields NodeTag.App 0us func argument
        | Let(TermId bound, TermId body) -> fields NodeTag.Let 0us bound body
        | BitVecType width -> fields NodeTag.BitVecType width 0u 0u
        | BitVecLiteral(width, AuxOffset literal) -> fields NodeTag.BitVecLiteral width literal 0u
        | BitVecOp(op, TermId left, TermId right) -> fields NodeTag.BitVecOp op left right
        | LinearRegion(permissions, byteLength, payloadB) ->
            fields NodeTag.LinearRegion permissions byteLength payloadB
        | Inductive(arity, TermId head, AuxOffset descriptor) -> fields NodeTag.Inductive arity head descriptor
        | LratDischarge(TermId goal, ObligationId obligation) -> fields NodeTag.LratDischarge 0us goal obligation
        | SbpfAnchor(TermId func, AuxOffset lowering) -> fields NodeTag.SbpfAnchor 0us func lowering

    /// Reads the fields a tag defines and drops the ones it fixes at 0.
    let private tryBody (node: Fields) : NodeBody voption =
        let a = node.PayloadA
        let b = node.PayloadB

        match node.Tag with
        | NodeTag.Universe -> ValueSome(Universe a)
        | NodeTag.Var -> ValueSome(Var a)
        | NodeTag.Pi -> ValueSome(Pi(TermId a, TermId b))
        | NodeTag.Lambda -> ValueSome(Lambda(TermId a, TermId b))
        | NodeTag.App -> ValueSome(App(TermId a, TermId b))
        | NodeTag.Let -> ValueSome(Let(TermId a, TermId b))
        | NodeTag.BitVecType -> ValueSome(BitVecType node.Aux16)
        | NodeTag.BitVecLiteral -> ValueSome(BitVecLiteral(node.Aux16, AuxOffset a))
        | NodeTag.BitVecOp -> ValueSome(BitVecOp(node.Aux16, TermId a, TermId b))
        | NodeTag.LinearRegion -> ValueSome(LinearRegion(node.Aux16, a, b))
        | NodeTag.Inductive -> ValueSome(Inductive(node.Aux16, TermId a, AuxOffset b))
        | NodeTag.LratDischarge -> ValueSome(LratDischarge(TermId a, ObligationId b))
        | NodeTag.SbpfAnchor -> ValueSome(SbpfAnchor(TermId a, AuxOffset b))
        | _ -> ValueNone

    let private grade (multiplicity: Multiplicity) : uint32 =
        match multiplicity with
        | Erased -> 0u
        | Linear -> 1u
        | Unrestricted -> 2u

    let private tryMultiplicity (word0: uint32) : Multiplicity voption =
        match (word0 >>> 8) &&& 7u with
        | 0u -> ValueSome Erased
        | 1u -> ValueSome Linear
        | 2u -> ValueSome Unrestricted
        | _ -> ValueNone

    let private knownFlags: uint32 =
        uint32 (NodeFlags.ProofIrrelevant ||| NodeFlags.ImplicitBinder)

    /// Bits 13..15 of Word 0.
    [<Literal>]
    let private ReservedFlagBits = 0xE000u

    let encodeNode (node: ArenaNode) : uint32[] =
        let body = toFields node.Body

        let word0 =
            uint32 body.Tag
            ||| (grade node.Multiplicity <<< 8)
            ||| uint32 node.Flags
            ||| (uint32 body.Aux16 <<< 16)

        [| word0
           body.PayloadA
           body.PayloadB
           Fnv1a.hashNode word0 body.PayloadA body.PayloadB |]

    let encode (nodes: ArenaNode[]) : uint32[] = Array.collect encodeNode nodes

    let private requiredFlag (tag: byte) : uint32 =
        match tag with
        | NodeTag.LratDischarge -> FeatureFlag.HasLrat
        | NodeTag.SbpfAnchor -> FeatureFlag.HasSbpfV3
        | _ -> 0u

    /// Rebuilds the typed node, or nothing if a reserved bit or a fixed-zero field is set.
    let private tryNode (word0: uint32) (raw: Fields) (body: NodeBody) : ArenaNode voption =
        let isCanonical =
            toFields body = raw
            && word0 &&& ReservedFlagBits = 0u
            && (raw.Tag <> NodeTag.Universe || (word0 >>> 8) &&& 7u = 0u)

        match tryMultiplicity word0 with
        | ValueSome multiplicity when isCanonical ->
            ValueSome
                { Multiplicity = multiplicity
                  Flags = LanguagePrimitives.EnumOfValue(word0 &&& knownFlags)
                  Body = body }
        | ValueSome _
        | ValueNone -> ValueNone

    let private decodeNode (featureFlags: uint32) (words: uint32[]) (index: int) : Result<ArenaNode, DecodeError> =
        let start = index * Layout.NodeWords
        let word0, word1, word2 = words[start], words[start + 1], words[start + 2]
        let raw = fields (byte word0) (uint16 (word0 >>> 16)) word1 word2
        let flag = requiredFlag raw.Tag

        let fault status : Result<ArenaNode, DecodeError> =
            Error
                { Status = status
                  Section = ArenaSection
                  WordOffset = start }

        match tryBody raw with
        | ValueSome body when featureFlags &&& flag = flag ->
            match tryNode word0 raw body with
            | ValueNone -> fault StatusCode.ERR_ARENA_RESERVED_NODE_BITS
            | ValueSome node when Fnv1a.hashNode word0 word1 word2 = words[start + 3] -> Ok node
            | ValueSome _ -> fault StatusCode.ERR_ARENA_HASH32_MISMATCH
        | ValueSome _
        | ValueNone -> fault StatusCode.ERR_ARENA_UNKNOWN_TAG

    let decode (featureFlags: uint32) (words: uint32[]) : Result<ArenaNode[], DecodeError> =
        Decoding.readCount (uint32 (words.Length / Layout.NodeWords)) (decodeNode featureFlags words)
