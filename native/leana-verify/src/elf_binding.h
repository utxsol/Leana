/* The match between a deployable sBPF v3 .so and the certificate that describes it. */
#ifndef LEANA_VERIFY_ELF_BINDING_H
#define LEANA_VERIFY_ELF_BINDING_H

#include "sbpf_section.h"

/* The headers of a two-segment file, .rodata as large as the auxiliary pool may be and .text as
   large as Section 4 may be (.kcert.md section 2). */
#define PROGRAM_MAX_BYTES ((size_t)(64 + 2 * 56 + 8388608 + 1048576))

/* A longer file is read only up to this length, which already matches no certificate. */
#define PROGRAM_READ_LIMIT (PROGRAM_MAX_BYTES + 1)

/* Checks the file against LELF-ABI sections 1 to 3, and its .text, .rodata and entry point against
   the certificate (section 6). Returns NULL when all agree, or the first rule that fails. */
const char *elf_binding_check(const struct input_file *program, const struct sbpf_section *section);

#endif
