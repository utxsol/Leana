#include "kernel_status.h"

#include <stddef.h>

struct status_entry {
    uint32_t code;
    const char *name;
};

/* The host-only codes 0x0601 and 0x0602 are left out: a kernel must never return them. */
static const struct status_entry REGISTRY[] = {
    {0x0000, "OK_VERIFIED"},
    {0x0101, "ERR_HDR_TRUNCATED"},
    {0x0102, "ERR_HDR_BAD_MAGIC"},
    {0x0103, "ERR_HDR_UNSUPPORTED_VERSION"},
    {0x0104, "ERR_HDR_RESERVED_BITS"},
    {0x0105, "ERR_HDR_LENGTH_MISMATCH"},
    {0x0106, "ERR_HDR_CAPACITY_EXCEEDED"},
    {0x0107, "ERR_HDR_FLAG_SECTION_CONFLICT"},
    {0x0108, "ERR_HDR_SHA256_MISMATCH"},
    {0x0201, "ERR_ARENA_EMPTY_OR_BAD_ROOT"},
    {0x0202, "ERR_ARENA_UNKNOWN_TAG"},
    {0x0203, "ERR_ARENA_RESERVED_NODE_BITS"},
    {0x0204, "ERR_ARENA_ACYCLICITY_VIOLATION"},
    {0x0205, "ERR_ARENA_HASH32_MISMATCH"},
    {0x0206, "ERR_AUX_MALFORMED_RECORD"},
    {0x0207, "ERR_AUX_BAD_OFFSET"},
    {0x0208, "ERR_AUX_NONCANONICAL_LITERAL"},
    {0x0301, "ERR_TC_UNBOUND_VAR"},
    {0x0302, "ERR_TC_UNIVERSE_VIOLATION"},
    {0x0303, "ERR_TC_TYPE_MISMATCH"},
    {0x0304, "ERR_TC_NOT_A_FUNCTION"},
    {0x0305, "ERR_TC_BITVEC_WIDTH_MISMATCH"},
    {0x0306, "ERR_QTT_LINEAR_DROPPED"},
    {0x0307, "ERR_QTT_LINEAR_DUPLICATED"},
    {0x0308, "ERR_QTT_ERASED_IN_RUNTIME"},
    {0x0309, "ERR_NBE_STEP_LIMIT"},
    {0x0401, "ERR_LRAT_TRUNCATED_STREAM"},
    {0x0402, "ERR_LRAT_BAD_OBLIGATION_ID"},
    {0x0403, "ERR_LRAT_BAD_OP_OR_VAR"},
    {0x0404, "ERR_LRAT_CLAUSE_ID_ORDER"},
    {0x0405, "ERR_LRAT_RUP_FAILED"},
    {0x0406, "ERR_LRAT_RAT_FAILED"},
    {0x0407, "ERR_LRAT_NO_EMPTY_CLAUSE"},
    {0x0408, "ERR_LRAT_GOAL_CNF_MISMATCH"},
    {0x0501, "ERR_SBPF_BAD_SUBHEADER"},
    {0x0502, "ERR_SBPF_ILLEGAL_OPCODE"},
    {0x0503, "ERR_SBPF_JUMP_OUT_OF_BOUNDS"},
    {0x0504, "ERR_SBPF_STACK_FRAME_BREACH"},
    {0x0505, "ERR_SBPF_MEMORY_SANDBOX"},
    {0x0506, "ERR_SBPF_CU_BOUND_EXCEEDED"},
    {0x0507, "ERR_SBPF_FORBIDDEN_SYSCALL"},
    {0x0508, "ERR_SBPF_LOWERING_MISMATCH"},
};

#define REGISTRY_LENGTH (sizeof REGISTRY / sizeof REGISTRY[0])
#define STATUS_CLASS_SHIFT 8

const char *kernel_status_name(uint32_t status)
{
    for (size_t index = 0; index < REGISTRY_LENGTH; index++) {
        if (REGISTRY[index].code == status) {
            return REGISTRY[index].name;
        }
    }
    return NULL;
}

int kernel_status_exit_code(uint32_t status)
{
    if (status == KERNEL_STATUS_OK) {
        return EXIT_VERIFIED;
    }
    if (kernel_status_name(status) == NULL) {
        return EXIT_KERNEL_CONTRACT;
    }
    return (int)(status >> STATUS_CLASS_SHIFT);
}
