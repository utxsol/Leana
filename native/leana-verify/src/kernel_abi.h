/* The two kernel functions this tool calls. They are defined by the extracted kernel. */
#ifndef LEANA_VERIFY_KERNEL_ABI_H
#define LEANA_VERIFY_KERNEL_ABI_H

#include <stddef.h>
#include <stdint.h>

/* Upper bound on any scratch size the kernel may ask for (64 MiB). */
#define LEANA_MAX_SCRATCH_WORDS UINT32_C(16777216)

/* Scratch words needed for these four header counts. Total: accepts any values. */
uint32_t Leana_Entry_Pulse_required_scratch_words(uint32_t node_count,
                                                  uint32_t aux_pool_words,
                                                  uint32_t lrat_word_count,
                                                  uint32_t sbpf_word_count);

/* Runs the kernel and returns a .kcert status code. Never writes to `input`. */
uint32_t Leana_Entry_Pulse_verify_kcert_buffer(const uint8_t *input,
                                               size_t input_len,
                                               uint32_t *scratch,
                                               size_t scratch_len);

#endif
