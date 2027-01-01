/* Runs one .kcert file through the kernel of the libleana_kernel.so this program is linked
   against, and reports the verdict as leana-verify does, so run-corpus.sh judges both alike. It is
   built with ASan and UBSan against a sanitized library (LSEC-QA section 2). The input and scratch
   buffers have their exact sizes, so an access past the end of either is reported.

   usage: kernel-corpus-driver <file.kcert> [short-scratch]
   The kernel runs once for each scratch fill, with the scratch it asks for or, for short-scratch,
   one word less. All runs must give the same status. */
#include "../src/input_file.h"
#include "../src/kernel_abi.h"
#include "../src/kernel_call.h"
#include "../src/kernel_status.h"

#include <inttypes.h>
#include <stdbool.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

static const uint32_t SCRATCH_FILLS[] = {UINT32_C(0x00000000), UINT32_C(0xAAAAAAAA),
                                         UINT32_C(0xFFFFFFFF)};

#define FILL_COUNT (sizeof SCRATCH_FILLS / sizeof SCRATCH_FILLS[0])

/* One kernel call with its own scratch of exactly `words` words. */
static bool run_filled(const struct input_file *file, uint32_t words, uint32_t fill,
                       uint32_t *status)
{
    uint32_t *scratch = malloc(words * sizeof *scratch);
    if (scratch == NULL && words != 0) {
        fprintf(stderr, "kernel-corpus-driver: out of memory\n");
        return false;
    }
    for (uint32_t index = 0; index < words; index++) {
        scratch[index] = fill;
    }
    *status = Leana_Entry_Pulse_verify_kcert_buffer(file->bytes, file->length, scratch, words);
    free(scratch);
    return true;
}

static int judge(const struct input_file *file, uint32_t words)
{
    uint32_t statuses[FILL_COUNT];
    for (size_t index = 0; index < FILL_COUNT; index++) {
        if (!run_filled(file, words, SCRATCH_FILLS[index], &statuses[index])) {
            return EXIT_USAGE_OR_IO;
        }
        if (statuses[index] != statuses[0]) {
            fprintf(stderr, "kernel-corpus-driver: the verdict depends on the scratch contents\n");
            return EXIT_KERNEL_CONTRACT;
        }
    }
    if (statuses[0] != KERNEL_STATUS_OK) {
        return kernel_call_report_rejection(statuses[0]);
    }
    printf("0x0000 OK_VERIFIED: Stages 1 to 4 passed.\n");
    return EXIT_VERIFIED;
}

static int check_file(const struct input_file *file, bool is_short)
{
    uint32_t words = kernel_call_scratch_words(file);
    if (words > LEANA_MAX_SCRATCH_WORDS || (is_short && words == 0)) {
        fprintf(stderr, "kernel-corpus-driver: cannot supply %" PRIu32 " scratch words%s\n", words,
                is_short ? " less one" : "");
        return EXIT_KERNEL_CONTRACT;
    }
    return judge(file, is_short ? words - 1 : words);
}

int main(int argc, char **argv)
{
    bool is_short = argc == 3 && strcmp(argv[2], "short-scratch") == 0;
    if (argc != 2 && !is_short) {
        fprintf(stderr, "usage: kernel-corpus-driver <file.kcert> [short-scratch]\n");
        return EXIT_USAGE_OR_IO;
    }
    struct input_file file;
    const char *error;
    if (input_file_read(argv[1], KCERT_READ_LIMIT, &file, &error) != 0) {
        fprintf(stderr, "kernel-corpus-driver: %s: %s\n", argv[1], error);
        return EXIT_USAGE_OR_IO;
    }
    int exit_code = check_file(&file, is_short);
    free(file.bytes);
    return exit_code;
}
