namespace Leana.Wire

open System

/// The status registry of `.kcert` v1.0 section 7. Case names are the symbolic names of the spec.
type StatusCode =
    | OK_VERIFIED = 0x0000u
    | ERR_HDR_TRUNCATED = 0x0101u
    | ERR_HDR_BAD_MAGIC = 0x0102u
    | ERR_HDR_UNSUPPORTED_VERSION = 0x0103u
    | ERR_HDR_RESERVED_BITS = 0x0104u
    | ERR_HDR_LENGTH_MISMATCH = 0x0105u
    | ERR_HDR_CAPACITY_EXCEEDED = 0x0106u
    | ERR_HDR_FLAG_SECTION_CONFLICT = 0x0107u
    | ERR_HDR_SHA256_MISMATCH = 0x0108u
    | ERR_ARENA_EMPTY_OR_BAD_ROOT = 0x0201u
    | ERR_ARENA_UNKNOWN_TAG = 0x0202u
    | ERR_ARENA_RESERVED_NODE_BITS = 0x0203u
    | ERR_ARENA_ACYCLICITY_VIOLATION = 0x0204u
    | ERR_ARENA_HASH32_MISMATCH = 0x0205u
    | ERR_AUX_MALFORMED_RECORD = 0x0206u
    | ERR_AUX_BAD_OFFSET = 0x0207u
    | ERR_AUX_NONCANONICAL_LITERAL = 0x0208u
    | ERR_TC_UNBOUND_VAR = 0x0301u
    | ERR_TC_UNIVERSE_VIOLATION = 0x0302u
    | ERR_TC_TYPE_MISMATCH = 0x0303u
    | ERR_TC_NOT_A_FUNCTION = 0x0304u
    | ERR_TC_BITVEC_WIDTH_MISMATCH = 0x0305u
    | ERR_QTT_LINEAR_DROPPED = 0x0306u
    | ERR_QTT_LINEAR_DUPLICATED = 0x0307u
    | ERR_QTT_ERASED_IN_RUNTIME = 0x0308u
    | ERR_NBE_STEP_LIMIT = 0x0309u
    | ERR_LRAT_TRUNCATED_STREAM = 0x0401u
    | ERR_LRAT_BAD_OBLIGATION_ID = 0x0402u
    | ERR_LRAT_BAD_OP_OR_VAR = 0x0403u
    | ERR_LRAT_CLAUSE_ID_ORDER = 0x0404u
    | ERR_LRAT_RUP_FAILED = 0x0405u
    | ERR_LRAT_RAT_FAILED = 0x0406u
    | ERR_LRAT_NO_EMPTY_CLAUSE = 0x0407u
    | ERR_LRAT_GOAL_CNF_MISMATCH = 0x0408u
    | ERR_SBPF_BAD_SUBHEADER = 0x0501u
    | ERR_SBPF_ILLEGAL_OPCODE = 0x0502u
    | ERR_SBPF_JUMP_OUT_OF_BOUNDS = 0x0503u
    | ERR_SBPF_STACK_FRAME_BREACH = 0x0504u
    | ERR_SBPF_MEMORY_SANDBOX = 0x0505u
    | ERR_SBPF_CU_BOUND_EXCEEDED = 0x0506u
    | ERR_SBPF_FORBIDDEN_SYSCALL = 0x0507u
    | ERR_SBPF_LOWERING_MISMATCH = 0x0508u
    | ERR_HOST_NULL_OR_MISALIGNED = 0x0601u
    | ERR_HOST_PARITY_DIVERGENCE = 0x0602u

/// The exact 32-bit word a kernel returned. It is never reinterpreted, so a value outside the
/// registry stays visible instead of being folded into a known code.
[<Struct>]
type KernelStatus = KernelStatus of uint32

module KernelStatus =

    let ofCode (code: StatusCode) : KernelStatus = KernelStatus(uint32 code)

    let value (KernelStatus raw: KernelStatus) : uint32 = raw

    /// The registry entry for this word, or `ValueNone` when the spec does not define it.
    let tryCode (KernelStatus raw: KernelStatus) : StatusCode voption =
        let code = LanguagePrimitives.EnumOfValue<uint32, StatusCode> raw
        if Enum.IsDefined code then ValueSome code else ValueNone

    let describe (status: KernelStatus) : string =
        match tryCode status with
        | ValueSome code -> $"0x%04X{value status} {code}"
        | ValueNone -> $"0x%04X{value status} (not in the .kcert v1.0 registry)"
