#include "sbpf_section.h"

#include "kcert_layout.h"
#include "little_endian.h"

#include <string.h>

#define WORD_BYTES 4
#define NODE_BYTES 16
#define INSTRUCTION_BYTES 8

#define FLAG_HAS_SBPF_V3 UINT32_C(0x0002)
#define RECORD_KIND_MASK UINT32_C(0xFFFF)
#define RECORD_LENGTH_SHIFT 16
#define RECORD_RODATA_DATA UINT32_C(0x0007)

/* The sub-header of Section 4 (.kcert.md section 6). */
#define SUBHEADER_BYTES 32
#define SBPF_VERSION_OFFSET 0
#define INSN_COUNT_OFFSET 4
#define ENTRYPOINT_PC_OFFSET 8
#define RODATA_BYTE_LEN_OFFSET 20
#define SBPF_VERSION UINT32_C(3)

struct rodata_record {
    const uint8_t *bytes;
    size_t length;
};

/* Finds the next RODATA_DATA record at or after `*position` and moves past it. Returns false at the
   end of the pool, or at a record that overruns it, which Stage 2 has already ruled out. */
static bool next_rodata_record(const struct sbpf_section *section, size_t *position,
                               struct rodata_record *record)
{
    while (section->aux_pool_bytes - *position >= WORD_BYTES) {
        uint32_t header = load_le32(section->aux_pool + *position);
        size_t length = (size_t)(header >> RECORD_LENGTH_SHIFT) * WORD_BYTES;
        size_t start = *position + WORD_BYTES;
        if (length > section->aux_pool_bytes - start) {
            return false;
        }
        *position = start + length;
        if ((header & RECORD_KIND_MASK) == RECORD_RODATA_DATA) {
            record->bytes = section->aux_pool + start;
            record->length = length;
            return true;
        }
    }
    return false;
}

static size_t rodata_record_bytes(const struct sbpf_section *section)
{
    struct rodata_record record;
    size_t position = 0;
    size_t total = 0;
    while (next_rodata_record(section, &position, &record)) {
        total += record.length;
    }
    return total;
}

static const char *read_subheader(const uint8_t *block, size_t block_bytes,
                                  struct sbpf_section *section)
{
    if (block_bytes < SUBHEADER_BYTES) {
        return "Section 4 is shorter than its sub-header";
    }
    if (load_le32(block + SBPF_VERSION_OFFSET) != SBPF_VERSION) {
        return "Section 4 does not declare sbpf_version 3";
    }
    section->text = block + SUBHEADER_BYTES;
    section->text_bytes = block_bytes - SUBHEADER_BYTES;
    section->entrypoint_pc = load_le32(block + ENTRYPOINT_PC_OFFSET);
    uint64_t instructions = load_le32(block + INSN_COUNT_OFFSET);
    if (instructions == 0 || instructions * INSTRUCTION_BYTES != section->text_bytes) {
        return "insn_count does not match the length of Section 4";
    }
    if (section->entrypoint_pc >= instructions) {
        return "entrypoint_pc is outside Section 4";
    }
    section->rodata_bytes = load_le32(block + RODATA_BYTE_LEN_OFFSET);
    if (section->rodata_bytes != rodata_record_bytes(section)) {
        return "rodata_byte_len does not match the RODATA_DATA records";
    }
    return NULL;
}

const char *sbpf_section_find(const struct input_file *certificate, struct sbpf_section *section)
{
    const uint8_t *bytes = certificate->bytes;
    if (certificate->length < KCERT_HEADER_BYTES) {
        return "the certificate has no header";
    }
    if ((load_le32(bytes + KCERT_FEATURE_FLAGS_OFFSET) & FLAG_HAS_SBPF_V3) == 0) {
        return "the certificate carries no sBPF program (HAS_SBPF_V3 is off)";
    }
    /* Each count is below 2^32 and size_t has 64 bits, so these sums cannot wrap. */
    size_t arena = (size_t)load_le32(bytes + KCERT_NODE_COUNT_OFFSET) * NODE_BYTES;
    size_t aux = (size_t)load_le32(bytes + KCERT_AUX_POOL_WORDS_OFFSET) * WORD_BYTES;
    size_t lrat = (size_t)load_le32(bytes + KCERT_LRAT_WORD_COUNT_OFFSET) * WORD_BYTES;
    size_t sbpf = (size_t)load_le32(bytes + KCERT_SBPF_WORD_COUNT_OFFSET) * WORD_BYTES;
    if (KCERT_HEADER_BYTES + arena + aux + lrat + sbpf != certificate->length) {
        return "the certificate's sections do not add up to its length";
    }
    section->aux_pool = bytes + KCERT_HEADER_BYTES + arena;
    section->aux_pool_bytes = aux;
    return read_subheader(section->aux_pool + aux + lrat, sbpf, section);
}

bool sbpf_section_rodata_equals(const struct sbpf_section *section, const uint8_t *rodata)
{
    struct rodata_record record;
    size_t position = 0;
    size_t compared = 0;
    while (next_rodata_record(section, &position, &record)) {
        if (memcmp(record.bytes, rodata + compared, record.length) != 0) {
            return false;
        }
        compared += record.length;
    }
    return true;
}
