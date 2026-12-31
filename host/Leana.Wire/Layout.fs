namespace Leana.Wire

/// Fixed numbers of the `.kcert` v1.0 layout (`.kcert.md` sections 2 to 6).
module Layout =

    [<Literal>]
    let WordBytes = 4

    [<Literal>]
    let HeaderWords = 16

    [<Literal>]
    let HeaderBytes = 64

    /// "LNAC" read as a little-endian word.
    [<Literal>]
    let Magic = 0x43414E4Cu

    [<Literal>]
    let MajorVersion = 1us

    [<Literal>]
    let NodeWords = 4

    [<Literal>]
    let MaxNodeCount = 1_048_576

    [<Literal>]
    let MaxAuxPoolWords = 2_097_152

    [<Literal>]
    let MaxLratWords = 4_194_304

    [<Literal>]
    let MaxSbpfWords = 262_144

    /// Length of a certificate whose four sections all sit at their ceilings.
    [<Literal>]
    let MaxCertificateBytes = 42_991_680

    [<Literal>]
    let SbpfSubheaderWords = 8

    [<Literal>]
    let SbpfVersion = 3u

    [<Literal>]
    let MaxLratVarId = 262_144u

/// Word positions inside the 16-word file header.
module HeaderIndex =

    [<Literal>]
    let Magic = 0

    [<Literal>]
    let Version = 1

    [<Literal>]
    let FeatureFlags = 2

    [<Literal>]
    let RootTheoremId = 3

    [<Literal>]
    let NodeCount = 4

    [<Literal>]
    let AuxPoolWords = 5

    [<Literal>]
    let LratWordCount = 6

    [<Literal>]
    let SbpfWordCount = 7

    [<Literal>]
    let PayloadSha256 = 8

module FeatureFlag =

    [<Literal>]
    let HasLrat = 0x0001u

    [<Literal>]
    let HasSbpfV3 = 0x0002u

    [<Literal>]
    let LinearQttStrict = 0x0004u

    [<Literal>]
    let HasX64Metadata = 0x0008u

    [<Literal>]
    let Reserved = 0xFFFFFFF0u

module NodeTag =

    [<Literal>]
    let Universe = 0x01uy

    [<Literal>]
    let Var = 0x02uy

    [<Literal>]
    let Pi = 0x03uy

    [<Literal>]
    let Lambda = 0x04uy

    [<Literal>]
    let App = 0x05uy

    [<Literal>]
    let Let = 0x06uy

    [<Literal>]
    let BitVecType = 0x07uy

    [<Literal>]
    let BitVecLiteral = 0x08uy

    [<Literal>]
    let BitVecOp = 0x09uy

    [<Literal>]
    let LinearRegion = 0x0Auy

    [<Literal>]
    let Inductive = 0x0Buy

    [<Literal>]
    let LratDischarge = 0x0Cuy

    [<Literal>]
    let SbpfAnchor = 0x0Duy

module AuxKind =

    [<Literal>]
    let Bv64Literal = 0x0001us

    [<Literal>]
    let InductiveDescriptor = 0x0002us

    [<Literal>]
    let SbpfRegion = 0x0003us

    [<Literal>]
    let SbpfLowerMap = 0x0004us

    [<Literal>]
    let X64LowerMap = 0x0005us

    [<Literal>]
    let LoopBound = 0x0006us

    [<Literal>]
    let RodataData = 0x0007us

    /// Reserved. Stage 2 accepts its shape; from Phase 2, Stage 6 rejects any certificate carrying it.
    [<Literal>]
    let LockstepWitness = 0x0008us

module LratOp =

    [<Literal>]
    let AddClause = 1u

    [<Literal>]
    let DeleteClause = 2u

    /// Bit 31 of a hint word marks a RAT witness.
    [<Literal>]
    let RatMarkerBit = 0x80000000u
