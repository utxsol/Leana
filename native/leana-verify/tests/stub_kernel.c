/* A stand-in for the extracted kernel, for tests of its callers. It verifies nothing.
 *
 *   "STUB" <u32 status>   returns that status word
 *   "ECHO" ...            returns a digest of every argument, so a test can prove they arrived intact
 *   anything else         returns STUB_NO_VERDICT, which is outside the status registry
 *
 *   node_count "GRDY"     makes the scratch helper ask for more than any kernel may
 *
 * It keeps the real kernel's contract: a scratch buffer below the required size gives 0x0106, scratch
 * is treated as garbage and overwritten, and every input byte is read so that a sanitizer sees a
 * wrong length. */
#include "../src/kernel_abi.h"

#include <string.h>

#define STUB_NO_VERDICT UINT32_C(0x0999)
#define STATUS_CAPACITY_EXCEEDED UINT32_C(0x0106)
#define HEADER_BYTES 64
#define COUNTS_OFFSET 0x10
#define COMMAND_BYTES 4
#define BASE_SCRATCH_WORDS UINT32_C(16)
#define GREEDY_NODE_COUNT UINT32_C(0x59445247)

static uint32_t load_le32(const uint8_t *bytes)
{
    return (uint32_t)bytes[0] | (uint32_t)bytes[1] << 8 | (uint32_t)bytes[2] << 16 |
           (uint32_t)bytes[3] << 24;
}

static uint32_t clamp(uint32_t value, uint32_t ceiling)
{
    return value < ceiling ? value : ceiling;
}

/* An arbitrary formula. Callers must not depend on it. */
uint32_t Leana_Entry_Pulse_required_scratch_words(uint32_t node_count,
                                                  uint32_t aux_pool_words,
                                                  uint32_t lrat_word_count,
                                                  uint32_t sbpf_word_count)
{
    if (node_count == GREEDY_NODE_COUNT) {
        return LEANA_MAX_SCRATCH_WORDS + 1;
    }
    return BASE_SCRATCH_WORDS + clamp(node_count, 1048576) + clamp(aux_pool_words, 2097152) +
           clamp(lrat_word_count, 4194304) + clamp(sbpf_word_count, 262144);
}

static uint32_t required_for(const uint8_t *input, size_t input_len)
{
    uint32_t counts[4] = {0, 0, 0, 0};
    if (input_len >= HEADER_BYTES) {
        for (size_t index = 0; index < 4; index++) {
            counts[index] = load_le32(input + COUNTS_OFFSET + 4 * index);
        }
    }
    return Leana_Entry_Pulse_required_scratch_words(counts[0], counts[1], counts[2], counts[3]);
}

static uint32_t add_byte(uint32_t digest, uint8_t value)
{
    return (digest ^ value) * UINT32_C(0x01000193);
}

static uint32_t digest_arguments(const uint8_t *input, size_t input_len, size_t scratch_len)
{
    uint32_t digest = UINT32_C(0x811C9DC5);
    for (size_t index = 0; index < input_len; index++) {
        digest = add_byte(digest, input[index]);
    }
    for (unsigned shift = 0; shift < 64; shift += 8) {
        digest = add_byte(digest, (uint8_t)((uint64_t)input_len >> shift));
    }
    for (unsigned shift = 0; shift < 64; shift += 8) {
        digest = add_byte(digest, (uint8_t)((uint64_t)scratch_len >> shift));
    }
    return digest;
}

uint32_t Leana_Entry_Pulse_verify_kcert_buffer(const uint8_t *input,
                                               size_t input_len,
                                               uint32_t *scratch,
                                               size_t scratch_len)
{
    if (scratch_len < required_for(input, input_len)) {
        return STATUS_CAPACITY_EXCEEDED;
    }
    for (size_t index = 0; index < scratch_len; index++) {
        scratch[index] = (uint32_t)index;
    }
    uint32_t digest = digest_arguments(input, input_len, scratch_len);
    if (input_len >= COMMAND_BYTES && memcmp(input, "ECHO", COMMAND_BYTES) == 0) {
        return digest;
    }
    if (input_len >= COMMAND_BYTES + 4 && memcmp(input, "STUB", COMMAND_BYTES) == 0) {
        return load_le32(input + COMMAND_BYTES);
    }
    return STUB_NO_VERDICT;
}
