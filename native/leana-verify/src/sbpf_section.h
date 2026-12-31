/* The program a certificate describes: Section 4 and the RODATA_DATA records of Section 2. */
#ifndef LEANA_VERIFY_SBPF_SECTION_H
#define LEANA_VERIFY_SBPF_SECTION_H

#include "input_file.h"

#include <stdbool.h>

struct sbpf_section {
    const uint8_t *text;
    size_t text_bytes;
    uint64_t entrypoint_pc;
    const uint8_t *aux_pool;
    size_t aux_pool_bytes;
    size_t rodata_bytes;
};

/* Locates the program inside a certificate that already passed Stages 1 to 4. Those stages leave
   the Section 4 sub-header to Stage 6, so every field used here is checked first. Returns NULL, or
   why the certificate describes no program that a file could be compared with. */
const char *sbpf_section_find(const struct input_file *certificate, struct sbpf_section *section);

/* Whether the concatenated RODATA_DATA records equal the `section->rodata_bytes` bytes at
   `rodata`. */
bool sbpf_section_rodata_equals(const struct sbpf_section *section, const uint8_t *rodata);

#endif
