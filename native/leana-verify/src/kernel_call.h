/* What every caller of the kernel does around it: sizing the scratch and reporting a rejection. */
#ifndef LEANA_VERIFY_KERNEL_CALL_H
#define LEANA_VERIFY_KERNEL_CALL_H

#include "input_file.h"

#include <stdint.h>

/* Asks the kernel how much scratch this input needs. An input without a whole header has no
   counts, so all four are zero. */
uint32_t kernel_call_scratch_words(const struct input_file *file);

/* Prints a rejection on stderr and returns the exit code for it. */
int kernel_call_report_rejection(uint32_t status);

#endif
