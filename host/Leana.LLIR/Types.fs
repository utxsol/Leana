/// The LLIR v1.0 data model (docs/LLIR.md sections 2 to 4).
///
/// Pairs never exist as SSA values: an operation that produces a `Pair` binds both halves
/// directly, so "non-nested" holds by construction. The only pair type is a function's return.
namespace Leana.LLIR

[<Struct>]
type ValueId = ValueId of int

[<Struct>]
type BlockId = BlockId of int

[<Struct>]
type SlotId = SlotId of int

[<Struct>]
type FunctionId = FunctionId of int

[<Struct>]
type RodataId = RodataId of int

type ScalarWidth =
    | Bits8
    | Bits16
    | Bits32
    | Bits64

/// Arithmetic and comparisons exist only at these two widths.
type AluWidth =
    | Alu32
    | Alu64

type Permission =
    | ReadOnly
    | ReadWrite

/// The part of a stack slot that a region covers.
[<Struct>]
type SlotWindow = { Slot: SlotId; Start: uint32 }

type RegionType =
    { Length: uint32
      Align: uint32
      Permission: Permission
      /// Set only for regions carved from a stack slot, which `stack_free` must get back.
      Window: SlotWindow voption }

type ValueType =
    | Scalar of ScalarWidth
    | Region of RegionType
    | StackToken of SlotId
    | CuToken

type ReturnType =
    | Single of ValueType
    | Pair of ValueType * ValueType

/// A literal takes its width from the position it is used in, and must fit that width.
[<Struct>]
type Operand =
    | Value of value: ValueId
    | Literal of literal: uint64

type BinaryOp =
    | Add
    | Sub
    | Mul
    | And
    | Or
    | Xor
    | Shl
    | LShr
    | AShr
    | UDivNz
    | URemNz

type UnaryOp =
    | Neg
    | Not

type SwapWidth =
    | Swap16
    | Swap32
    | Swap64

type Comparison =
    | Eq
    | Ne
    | ULt
    | ULe
    | UGt
    | UGe
    | SLt
    | SLe
    | SGt
    | SGe
    /// True when `left &&& right` is not zero.
    | BitTest

type Condition =
    { Width: AluWidth
      Comparison: Comparison
      Left: Operand
      Right: Operand }

/// The core v1.0 static syscalls, in mask-bit order (docs/LSBPF.md section 5).
type Syscall =
    | SolLog
    | SolLog64
    | SolLogComputeUnits
    | SolMemcpy
    | SolMemmove
    | SolMemcmp
    | SolMemset
    | SolInvokeSignedC
    | SolCreateProgramAddress
    | SolTryFindProgramAddress
    | SolSha256
    | SolKeccak256
    | SolBlake3
    | SolGetClockSysvar
    | SolGetRentSysvar
    | SolSetReturnData
    | SolGetReturnData
    | Abort

/// The linear compute-unit token an operation takes and gives back.
[<Struct>]
type CuThread = { Taken: ValueId; Returned: ValueId }

type LoadOperation =
    { Result: ValueId
      RegionOut: ValueId
      Region: ValueId
      Offset: Operand
      Width: ScalarWidth }

type StoreOperation =
    { RegionOut: ValueId
      Region: ValueId
      Offset: Operand
      Width: ScalarWidth
      Source: Operand }

type SplitOperation =
    { Low: ValueId
      High: ValueId
      Region: ValueId
      At: uint32 }

type JoinOperation =
    { Joined: ValueId
      Low: ValueId
      High: ValueId }

type RodataOperation =
    { Region: ValueId
      Symbol: RodataId
      /// Relative to the symbol, not to the start of `.rodata`.
      Start: uint32
      Length: uint32 }

type CopyOperation =
    { DestinationOut: ValueId
      SourceOut: ValueId
      Destination: ValueId
      Source: ValueId
      Length: uint32
      Cu: CuThread }

type FillOperation =
    { DestinationOut: ValueId
      Destination: ValueId
      Fill: Operand
      Length: uint32
      Cu: CuThread }

type CompareOperation =
    { Result: ValueId
      LeftOut: ValueId
      RightOut: ValueId
      Left: ValueId
      Right: ValueId
      Length: uint32
      Cu: CuThread }

type CallOperation =
    { Results: ValueId list
      Callee: FunctionId
      Arguments: Operand list
      Cu: CuThread }

type SyscallOperation =
    { Result: ValueId
      RegionsOut: ValueId list
      Syscall: Syscall
      Arguments: Operand list
      Cu: CuThread }

type ExternCallOperation =
    { Result: ValueId
      Symbol: string
      Arguments: Operand list
      Cu: CuThread }

type Instruction =
    | Binary of result: ValueId * width: AluWidth * operator: BinaryOp * left: Operand * right: Operand
    | Unary of result: ValueId * width: AluWidth * operator: UnaryOp * source: Operand
    | ByteSwap of result: ValueId * width: SwapWidth * source: Operand
    | ZeroExtend of result: ValueId * source: ValueId
    | Truncate of result: ValueId * target: ScalarWidth * source: ValueId
    | RegionLoad of LoadOperation
    | RegionStore of StoreOperation
    | RegionSplit of SplitOperation
    | RegionJoin of JoinOperation
    | RegionDowngrade of result: ValueId * region: ValueId
    | RegionFromRodata of RodataOperation
    /// Ends a read-only view of `.rodata`. The spec names no operation for this; see the
    /// contract question in the Window 1A packet.
    | RodataRelease of region: ValueId
    | StackAlloc of token: ValueId * slot: SlotId
    | StackAsRegion of region: ValueId * token: ValueId
    | StackFree of region: ValueId
    | MemCopyDisjoint of CopyOperation
    | MemSet of FillOperation
    | MemCompare of CompareOperation
    | CallDirect of CallOperation
    | SyscallStatic of SyscallOperation
    | ExternCCall of ExternCallOperation

type Edge =
    { Target: BlockId
      Arguments: Operand list }

type LoopBack =
    { /// How many times the loop body may run per entry, counting the first pass.
      MaxTrips: uint32
      Condition: Condition
      Header: Edge
      Exit: Edge }

type Terminator =
    | Branch of Edge
    | BranchIf of condition: Condition * whenTrue: Edge * whenFalse: Edge
    | BranchLoopBack of LoopBack
    | Return of values: Operand list * cu: ValueId
    | TrapAbort of reason: uint32

type Parameter = { Id: ValueId; Type: ValueType }

type Block =
    { Id: BlockId
      Parameters: Parameter list
      /// What this block deducts from the CuToken each time it runs, not counting callees.
      CuCharge: uint64
      Instructions: Instruction list
      Terminator: Terminator }

type StackSlot =
    { Id: SlotId; Size: uint32; Align: uint32 }

type FrameDescriptor =
    { Slots: StackSlot list
      /// Room the backends may use for spilled values and saved registers.
      SpillBytes: uint32
      FrameBytes: uint32 }

type ResourceClaims =
    { MaxCu: uint64
      MaxCallDepth: uint32
      MaxCumulativeStack: uint32
      SyscallMask: uint64 }

type Visibility =
    | Internal
    | ExportedEntrypoint

type Function =
    { Id: FunctionId
      Name: string
      Visibility: Visibility
      Parameters: ValueType list
      Returns: ReturnType
      Frame: FrameDescriptor
      Claims: ResourceClaims
      /// The first block is the entry. Its parameters are the function's, then the CuToken.
      Blocks: Block list }

type TargetProfile =
    | PortableDual
    | NativeX64Ext

type RodataSymbol =
    { Id: RodataId
      Name: string
      /// Offset from the start of `.rodata`, which is also its sBPF virtual address.
      Offset: uint32
      Align: uint32
      Bytes: byte list }

type Module =
    { Name: string
      Profile: TargetProfile
      Rodata: RodataSymbol list
      /// The C symbols a NativeX64Ext module may call.
      ExternSymbols: string list
      Functions: Function list }
