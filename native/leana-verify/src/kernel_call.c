#include "kernel_call.h"

#include "kcert_layout.h"
#include "kernel_abi.h"
#include "kernel_status.h"
#include "little_endian.h"

#include <inttypes.h>
#include <stdio.h>

uint32_t kernel_call_scratch_words(const struct input_file *file)
{
    if (file->length < KCERT_HEADER_BYTES) {
        return Leana_Entry_Pulse_required_scratch_words(0, 0, 0, 0);
    }
    const uint8_t *header = file->bytes;
    return Leana_Entry_Pulse_required_scratch_words(load_le32(header + KCERT_NODE_COUNT_OFFSET),
                                                    load_le32(header + KCERT_AUX_POOL_WORDS_OFFSET),
                                                    load_le32(header + KCERT_LRAT_WORD_COUNT_OFFSET),
                                                    load_le32(header + KCERT_SBPF_WORD_COUNT_OFFSET));
}

int kernel_call_report_rejection(uint32_t status)
{
    const char *name = kernel_status_name(status);
    if (name == NULL) {
        name = "is not a status the kernel may return; there is no verdict";
    }
    fprintf(stderr, "0x%04" PRIX32 " %s\n", status, name);
    return kernel_status_exit_code(status);
}
