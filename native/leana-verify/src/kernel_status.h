/* The kernel status registry of .kcert v1.0 section 7 and its mapping to OS exit codes. */
#ifndef LEANA_VERIFY_KERNEL_STATUS_H
#define LEANA_VERIFY_KERNEL_STATUS_H

#include <stdint.h>

#define KERNEL_STATUS_OK UINT32_C(0x0000)

/* Exit codes 1 to 5 are the class of a kernel status. Code 7 is reserved by the spec for a failed
   ELF binding, which this Phase 1 tool never attempts. */
#define EXIT_VERIFIED 0
#define EXIT_USAGE_OR_IO 8
/* The kernel returned a word it must never return, so there is no verdict to report. */
#define EXIT_KERNEL_CONTRACT 9

/* Symbolic name of a status the kernel may return, or NULL for any other word. */
const char *kernel_status_name(uint32_t status);

/* Never returns EXIT_VERIFIED for a status other than KERNEL_STATUS_OK. */
int kernel_status_exit_code(uint32_t status);

#endif
