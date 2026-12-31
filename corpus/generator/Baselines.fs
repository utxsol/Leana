namespace Leana.Corpus

open Leana.Wire

/// Certificates that Stages 1 to 4 accept. Every fault is an edit of one of these.
///
/// They are well-formed for Stages 1 to 4 only. None of them claims to pass Stage 5 or 6.
module Baselines =

    let private node (body: NodeBody) : ArenaNode =
        { Multiplicity = Erased
          Flags = NodeFlags.None
          Body = body }

    let private certificate (nodes: NodeBody list) : Certificate =
        { MinorVersion = 0us
          QttMode = Standard
          X64Metadata = Absent
          RootTheorem = TermId 0u
          Nodes = nodes |> List.map node |> Array.ofList
          AuxPool = [||]
          Obligations = [||]
          Sbpf = ValueNone }

    /// One Universe node and nothing else: the smallest certificate there is (80 bytes).
    let minimalCertificate: Certificate = certificate [ Universe 0u ]

    let minimal: Draft = Draft.ofCertificate minimalCertificate

    /// The minimal certificate with one aux record that no node refers to.
    let spareLiteral: Draft =
        Draft.ofCertificate
            { minimalCertificate with
                AuxPool = [| Bv64Literal 1UL |] }

    /// Node positions inside `terms`.
    module Term =
        let universe = 0
        let bitVecType = 1
        let literal = 2
        let op = 3
        let var = 4
        let pi = 5
        let lambda = 6
        let app = 7
        let let' = 8
        let region = 9
        let inductive = 10

    /// Aux offsets inside `terms`.
    module TermAux =
        let literal = 0u
        let descriptor = 3u

    /// One node of every tag that needs no feature flag.
    let termsCertificate: Certificate =
        let literal = TermId(uint32 Term.literal)
        let bitVecType = TermId(uint32 Term.bitVecType)

        { certificate
              [ Universe 1u
                BitVecType 8us
                BitVecLiteral(8us, AuxOffset TermAux.literal)
                BitVecOp(0us, literal, literal)
                Var 0u
                Pi(bitVecType, bitVecType)
                Lambda(bitVecType, TermId(uint32 Term.var))
                App(TermId(uint32 Term.lambda), literal)
                Let(literal, TermId(uint32 Term.app))
                LinearRegion(1us, 8u, uint32 Term.bitVecType)
                Inductive(1us, literal, AuxOffset TermAux.descriptor) ] with
            RootTheorem = TermId(uint32 Term.app)
            AuxPool =
                [| Bv64Literal 0xFFUL
                   InductiveDescriptor(0u, [| literal |]) |] }

    let terms: Draft = Draft.ofCertificate termsCertificate

    /// A literal node whose width and value the caller picks.
    let literal (width: uint16) (value: uint64) : Draft =
        Draft.ofCertificate
            { certificate [ BitVecLiteral(width, AuxOffset 0u) ] with
                AuxPool = [| Bv64Literal value |] }

    let private x = VarId 1u

    /// `(x) and (not x)`, refuted in one step.
    let contradictionObligation: Obligation =
        { MaxVarId = 1u
          InitialClauses = [| [| Positive x |]; [| Negative x |] |]
          Steps =
            [| Add
                   { ClauseId = ClauseId 3u
                     Literals = [||]
                     Hints = [| Rup(ClauseId 1u); Rup(ClauseId 2u) |] } |] }

    let private discharge (obligations: Obligation[]) : Certificate =
        { certificate [ Universe 0u; LratDischarge(TermId 0u, ObligationId 0u) ] with
            RootTheorem = TermId 1u
            Obligations = obligations }

    /// A 0x0C node over the smallest LRAT refutation.
    let proof: Draft = Draft.ofCertificate (discharge [| contradictionObligation |])

    let proofWith (obligations: Obligation[]) : Draft =
        Draft.ofCertificate (discharge obligations)

    /// `mov64 r0, 0` and `exit`.
    let private returnZero: uint64[] = [| 0x00000000_000000B7UL; 0x00000000_00000095UL |]

    let private sbpfBlock: SbpfBlock =
        { EntrypointPc = 0u
          MaxCuBudget = 2u
          StackFrameBytes = 0u
          RodataByteLength = 0u
          SyscallMask = 0UL
          Instructions = returnZero }

    /// A Section 4 that nothing in the Arena or aux pool refers to.
    let bareProgram: Draft =
        Draft.ofCertificate
            { minimalCertificate with
                QttMode = LinearStrict
                Sbpf = ValueSome sbpfBlock }

    /// Aux offsets inside `program`.
    module ProgramAux =
        let lowerMap = 0u
        let region = 5
        let regionPermissions = region + 4
        let loopBound = 10
        let maxTrips = loopBound + 3
        let witness = loopBound + 4
        let rodata = 15

    /// A 0x0D anchor with every aux record that needs HAS_SBPF_V3.
    let programCertificate: Certificate =
        { certificate [ BitVecType 64us; SbpfAnchor(TermId 0u, AuxOffset ProgramAux.lowerMap) ] with
            QttMode = LinearStrict
            RootTheorem = TermId 1u
            AuxPool =
                [| SbpfLowering
                       { EntrypointPc = 0u
                         MaxCuClaim = 2u
                         StackBytesClaim = 0u
                         RegionTableOffset = uint32 ProgramAux.region }
                   Region
                       { BaseVaddr = 8UL
                         ByteLength = 8u
                         Permissions = 1u }
                   BackEdgeBound
                       { BackEdgePc = 1u
                         HeaderPc = 0u
                         MaxTrips = 1u
                         Witness = TermId 0u }
                   RodataData [| 0u; 0u; 1u; 0u |] |]
            Sbpf = ValueSome { sbpfBlock with RodataByteLength = 16u } }

    let program: Draft = Draft.ofCertificate programCertificate

    /// SBPF_REGION and SBPF_LOWER_MAP are the two sBPF record kinds that do not need HAS_SBPF_V3.
    let unflaggedSbpfRecords: Draft =
        Draft.ofCertificate
            { minimalCertificate with
                AuxPool = Array.truncate 2 programCertificate.AuxPool }

    /// `program` with a literal node after its two nodes, and that literal's record at the end of the pool.
    let programWithLiteral: Draft =
        let literalOffset = uint32 program.Sections.AuxPool.Length

        Draft.ofCertificate
            { programCertificate with
                Nodes = Array.append programCertificate.Nodes [| node (BitVecLiteral(8us, AuxOffset literalOffset)) |]
                AuxPool = Array.append programCertificate.AuxPool [| Bv64Literal 1UL |] }

    let x64Certificate: Certificate =
        { minimalCertificate with
            X64Metadata = Declared
            AuxPool =
                [| X64Lowering
                       { TextOffset = 0u
                         TextLength = 16u
                         FrameBytes = 16u
                         AbiFlags = 0u } |] }

    let x64: Draft = Draft.ofCertificate x64Certificate

    /// Every section and every feature flag at once.
    let everythingCertificate: Certificate =
        { programCertificate with
            X64Metadata = Declared
            Nodes =
                Array.append
                    programCertificate.Nodes
                    [| node (Universe 0u)
                       node (LratDischarge(TermId 2u, ObligationId 0u)) |]
            AuxPool = Array.append programCertificate.AuxPool x64Certificate.AuxPool
            Obligations = [| contradictionObligation |] }

    /// Payload lengths of 52, 56, 60 and 64 bytes, around the SHA-256 padding boundary.
    let paddingEdge (armCount: int) : Draft =
        Draft.ofCertificate
            { minimalCertificate with
                AuxPool = [| InductiveDescriptor(0u, Array.create armCount (TermId 0u)) |] }
