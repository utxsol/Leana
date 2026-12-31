namespace Leana.Wire

open System

/// Index of an Arena node.
[<Struct>]
type TermId = TermId of uint32

/// Word offset of a record header inside the aux pool.
[<Struct>]
type AuxOffset = AuxOffset of uint32

/// Position of an obligation in the LRAT section.
[<Struct>]
type ObligationId = ObligationId of uint32

[<Struct>]
type ClauseId = ClauseId of uint32

[<Struct>]
type VarId = VarId of uint32

/// Quantitative grade stored in bits 8..10 of an Arena node.
type Multiplicity =
    | Erased
    | Linear
    | Unrestricted

/// Bits 11 and 12 of an Arena node.
[<Flags>]
type NodeFlags =
    | None = 0x0000u
    | ProofIrrelevant = 0x0800u
    | ImplicitBinder = 0x1000u

/// The tag-specific part of an Arena node. Fields that the node-tag table fixes at 0 are absent.
type NodeBody =
    | Universe of level: uint32
    | Var of index: uint32
    | Pi of domain: TermId * codomain: TermId
    | Lambda of parameterType: TermId * body: TermId
    | App of func: TermId * argument: TermId
    | Let of bound: TermId * body: TermId
    | BitVecType of width: uint16
    | BitVecLiteral of width: uint16 * literal: AuxOffset
    | BitVecOp of op: uint16 * left: TermId * right: TermId
    | LinearRegion of permissions: uint16 * byteLength: uint32 * payloadB: uint32
    | Inductive of arity: uint16 * head: TermId * descriptor: AuxOffset
    | LratDischarge of goal: TermId * obligation: ObligationId
    | SbpfAnchor of func: TermId * lowering: AuxOffset

/// An Arena node. Its hash32 is computed on encoding and checked on decoding.
type ArenaNode =
    { Multiplicity: Multiplicity
      Flags: NodeFlags
      Body: NodeBody }

type SbpfRegion =
    { BaseVaddr: uint64
      ByteLength: uint32
      Permissions: uint32 }

type SbpfLowerMap =
    { EntrypointPc: uint32
      MaxCuClaim: uint32
      StackBytesClaim: uint32
      RegionTableOffset: uint32 }

type X64LowerMap =
    { TextOffset: uint32
      TextLength: uint32
      FrameBytes: uint32
      AbiFlags: uint32 }

type LoopBound =
    { BackEdgePc: uint32
      HeaderPc: uint32
      MaxTrips: uint32
      Witness: TermId }

type AuxRecord =
    | Bv64Literal of value: uint64
    | InductiveDescriptor of inductiveId: uint32 * arms: TermId[]
    | Region of SbpfRegion
    | SbpfLowering of SbpfLowerMap
    | X64Lowering of X64LowerMap
    | BackEdgeBound of LoopBound
    | RodataData of words: uint32[]
    /// Reserved record kind 0x0008, carried as raw words.
    | LockstepWitness of words: uint32[]

/// A literal word is `2 * var_id`, plus 1 when negated.
type Literal =
    | Positive of VarId
    | Negative of VarId

/// An antecedent hint. `RatMarker` is a hint word with bit 31 set.
type Hint =
    | Rup of ClauseId
    | RatMarker of ClauseId

type AddClause =
    { ClauseId: ClauseId
      Literals: Literal[]
      Hints: Hint[] }

type DerivationStep =
    | Add of AddClause
    | Delete of ClauseId[]

/// One LRAT obligation. Its `obligation_id` is its position in the stream.
type Obligation =
    { MaxVarId: uint32
      InitialClauses: Literal[][]
      Steps: DerivationStep[] }

/// Section 4. `sbpf_version` and `insn_count` are implied by the format and the instruction array.
type SbpfBlock =
    { EntrypointPc: uint32
      MaxCuBudget: uint32
      StackFrameBytes: uint32
      RodataByteLength: uint32
      SyscallMask: uint64
      Instructions: uint64[] }

/// The header flag LINEAR_QTT_STRICT.
type QttMode =
    | Standard
    | LinearStrict

/// The header flag HAS_X64_METADATA.
type X64Metadata =
    | Absent
    | Declared

/// The typed form of a certificate. HAS_LRAT and HAS_SBPF_V3 follow from whether obligations and an
/// sBPF block are present.
type Certificate =
    { MinorVersion: uint16
      QttMode: QttMode
      X64Metadata: X64Metadata
      RootTheorem: TermId
      Nodes: ArenaNode[]
      AuxPool: AuxRecord[]
      Obligations: Obligation[]
      Sbpf: SbpfBlock voption }
