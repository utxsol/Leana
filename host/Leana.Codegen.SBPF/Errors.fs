namespace Leana.Codegen.SBPF

open Leana.LLIR

/// Why emitted bytecode is outside the subset of docs/LSBPF.md section 2.
type BytecodeFault =
    | IllegalOpcode of byte
    | NonZeroUnusedField
    | WriteToFramePointer
    | InvalidRegister of byte
    | ShiftOutOfRange of int32
    | DivisionByZeroImmediate
    | InvalidSwapWidth of int32
    | IncompleteWideLoad
    | JumpOutOfText of target: int
    | JumpIntoWideLoad of target: int
    | UnannotatedBackwardJump of target: int
    | UnknownSyscallHash of uint32
    | FallsOffTheEnd
    | CallNotToFunction of target: int
    | JumpLeavesFunction of target: int
    /// An r10 access that is not wholly inside its own function's frame.
    | StackAccessOutOfFrame of offset: int

type SbpfError =
    | ProfileNotPortable
    | UnknownEntrypoint of string
    /// A program entry takes the Sealevel input region and returns a `bv64` status, alone or
    /// paired with that region.
    | InvalidEntrypointSignature of FunctionId
    /// docs/LLIR.md section 5 gives pairs "r0 + caller-reserved stack slot" but no document says how
    /// the callee finds that slot, and docs/LSBPF.md section 3 bars it from the caller's frame.
    | PairReturnUnspecified of FunctionId
    | SyscallNotEmittable of Syscall
    | FrameBudgetExceeded of FunctionId * needed: uint32 * available: uint32
    | CuChargeExceeded of FunctionId * BlockId * emitted: uint64 * charged: uint64
    | CuClaimBelowEmitted of FunctionId * emitted: uint64 * claimed: uint64
    | BranchTooFar of distance: int
    | RodataInNullGuard of offset: uint32
    | RodataImageTooLarge of bytes: uint64
    | IllegalBytecode of pc: int * BytecodeFault
