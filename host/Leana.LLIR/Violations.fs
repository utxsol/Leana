namespace Leana.LLIR

/// Every reason the validator can reject a module.
type Violation =
    // Structure
    | EmptyModule
    | TooManyFunctions of int
    | TooManyBlocks of int
    | TooManyInstructions of int
    | TooManyValues of int
    | InvalidExternSymbol of string
    | DuplicateFunction of FunctionId
    | DuplicateFunctionName of string
    | InvalidFunctionName of string
    | InvalidModuleName of string
    | FunctionWithoutBlocks
    | DuplicateBlock
    | DuplicateValue
    | UnknownBlock of BlockId
    | UnreachableBlock
    | EntryBlockHasPredecessor
    | EntryParametersMismatch
    // SSA and types
    | UndefinedValue
    | DefinitionDoesNotDominateUse
    | TypeMismatch of expected: ValueType * actual: ValueType
    | ExpectedRegion of actual: ValueType
    | ExpectedScalar of actual: ValueType
    | LiteralTooWide of uint64 * ScalarWidth
    | NotALiteralType of ValueType
    | NotAWideningOrNarrowing
    | EdgeArgumentCount of expected: int * actual: int
    | ResultCount of expected: int * actual: int
    | ArgumentCount of expected: int * actual: int
    | UnknownFunction of FunctionId
    | UnknownRodata of RodataId
    | UnknownSlot of SlotId
    | DivisorMayBeZero
    | NotASignatureType of ValueType
    // Linear tokens
    | LinearValueDropped
    | LinearValueReused
    | LinearValueCaptured
    // Regions
    | PermissionDenied of needed: Permission
    | AccessOutOfBounds of regionLength: uint32
    | SplitOutOfBounds of regionLength: uint32
    | JoinNotAdjacent of low: ValueId * high: ValueId * cause: JoinCause
    | RegionLengthOverflow
    | InvalidAlignment of uint32
    | NotARodataView
    | CopyLengthOutOfBounds of regionLength: uint32
    // Stack
    | SlotAlreadyOpen of SlotId
    | StackFreeNeedsWholeSlot of SlotId
    | UninitializedStackRead of SlotId
    | InvalidSlot of SlotId
    | DuplicateSlot of SlotId
    | FrameBytesMismatch of declared: uint32 * computed: uint64
    | FrameTooLarge of uint32
    // Loops
    | UnannotatedBackEdge of BlockId
    | LoopHeaderDoesNotDominate of BlockId
    | LoopHeaderShared of BlockId
    | LoopTripsZero
    | LoopBoundNotJustified
    | LoopBoundUnderstated of claimed: uint32 * needed: uint64
    // Compute units, calls and syscalls
    | CuChargeTooLow of declared: uint64 * needed: uint64
    | CuClaimExceeded of claimed: uint64 * worstCase: uint64
    | CuClaimAboveCeiling of uint64
    | RecursiveCall
    | CallDepthExceeded of claimed: uint32 * actual: uint32
    | CallDepthClaimAboveCeiling of uint32
    | CumulativeStackExceeded of claimed: uint32 * actual: uint32
    | CumulativeStackClaimAboveCeiling of uint32
    | ReservedSyscallBit
    | SyscallNotDeclared of Syscall
    | SyscallNotExpressible of Syscall
    /// A syscall that writes a fixed-size struct needs a stack buffer.
    | SyscallBufferNotOnStack
    // Profiles and read-only data
    | TooManyParameters of limit: int * actual: int
    | ExternCallInPortableModule of string
    | SyscallInNativeModule of Syscall
    | ExternSymbolNotAllowed of string
    | DuplicateRodata of RodataId
    | RodataBelowNullGuard of offset: uint32
    | RodataMisaligned
    | RodataOverlap
    | RodataEmpty
    | RodataTooLarge of bytes: uint64

[<Struct>]
type Location =
    { Function: FunctionId voption
      Block: BlockId voption
      Value: ValueId voption }

type ValidationError =
    { Location: Location
      Violation: Violation }

module Location =
    let wholeModule: Location =
        { Function = ValueNone
          Block = ValueNone
          Value = ValueNone }

    let inFunction (id: FunctionId) : Location =
        { wholeModule with
            Function = ValueSome id }

    let inBlock (functionId: FunctionId) (block: BlockId) : Location =
        { inFunction functionId with
            Block = ValueSome block }

    let atValue (functionId: FunctionId) (block: BlockId) (value: ValueId) : Location =
        { inBlock functionId block with
            Value = ValueSome value }

module Violation =
    let at (location: Location) (violation: Violation) : ValidationError =
        { Location = location
          Violation = violation }
