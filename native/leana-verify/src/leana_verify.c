/* leana-verify: checks one .kcert file with the extracted kernel. */
#include "kcert_file.h"
#include "kernel_abi.h"
#include "kernel_status.h"

#include <inttypes.h>
#include <stdbool.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

/* Header length and the byte offsets of the four section counts (.kcert.md section 2). */
#define HEADER_BYTES 64
#define NODE_COUNT_OFFSET 0x10
#define AUX_POOL_WORDS_OFFSET 0x14
#define LRAT_WORD_COUNT_OFFSET 0x18
#define SBPF_WORD_COUNT_OFFSET 0x1C

#define SHARED_OBJECT_SUFFIX ".so"

static uint32_t load_le32(const uint8_t *bytes)
{
    return (uint32_t)bytes[0] | (uint32_t)bytes[1] << 8 | (uint32_t)bytes[2] << 16 |
           (uint32_t)bytes[3] << 24;
}

/* Asks the kernel how much scratch this input needs. An input without a whole header has no
   counts, so all four are zero. */
static uint32_t required_scratch_words(const struct kcert_file *file)
{
    if (file->length < HEADER_BYTES) {
        return Leana_Entry_Pulse_required_scratch_words(0, 0, 0, 0);
    }
    return Leana_Entry_Pulse_required_scratch_words(load_le32(file->bytes + NODE_COUNT_OFFSET),
                                                    load_le32(file->bytes + AUX_POOL_WORDS_OFFSET),
                                                    load_le32(file->bytes + LRAT_WORD_COUNT_OFFSET),
                                                    load_le32(file->bytes + SBPF_WORD_COUNT_OFFSET));
}

static bool is_shared_object(const char *argument)
{
    size_t length = strlen(argument);
    size_t suffix = strlen(SHARED_OBJECT_SUFFIX);
    return length >= suffix && strcmp(argument + length - suffix, SHARED_OBJECT_SUFFIX) == 0;
}

static int reject_arguments(int argc, char **argv)
{
    for (int index = 1; index < argc; index++) {
        if (is_shared_object(argv[index])) {
            fprintf(stderr,
                    "leana-verify: %s: checking a .so against a certificate is not supported yet "
                    "(ELF binding is Phase 2). Nothing was verified.\n",
                    argv[index]);
            return EXIT_USAGE_OR_IO;
        }
    }
    fprintf(stderr, "usage: leana-verify <file.kcert>\n");
    return EXIT_USAGE_OR_IO;
}

static int report_success(void)
{
    printf("0x0000 OK_VERIFIED: Stages 1 to 4 passed.\n"
           "NOT CHECKED: Stage 5 (typechecking, linearity, goal binding) and Stage 6 (sBPF sandbox "
           "and lowering). This is not a full verification.\n");
    /* Without this line on screen, exit code 0 would claim too much. */
    if (fflush(stdout) != 0) {
        fprintf(stderr, "leana-verify: cannot write the result\n");
        return EXIT_USAGE_OR_IO;
    }
    return EXIT_VERIFIED;
}

static int report(uint32_t status)
{
    if (status == KERNEL_STATUS_OK) {
        return report_success();
    }
    const char *name = kernel_status_name(status);
    if (name == NULL) {
        name = "is not a status the kernel may return; there is no verdict";
    }
    fprintf(stderr, "0x%04" PRIX32 " %s\n", status, name);
    return kernel_status_exit_code(status);
}

static int verify(const struct kcert_file *file)
{
    uint32_t words = required_scratch_words(file);
    if (words > LEANA_MAX_SCRATCH_WORDS) {
        fprintf(stderr, "leana-verify: the kernel asked for %" PRIu32 " scratch words\n", words);
        return EXIT_KERNEL_CONTRACT;
    }
    uint32_t *scratch = calloc(words == 0 ? 1 : words, sizeof *scratch);
    if (scratch == NULL) {
        fprintf(stderr, "leana-verify: out of memory\n");
        return EXIT_USAGE_OR_IO;
    }
    uint32_t status =
        Leana_Entry_Pulse_verify_kcert_buffer(file->bytes, file->length, scratch, words);
    free(scratch);
    return report(status);
}

int main(int argc, char **argv)
{
    if (argc != 2 || is_shared_object(argv[1])) {
        return reject_arguments(argc, argv);
    }
    struct kcert_file file;
    const char *error;
    if (kcert_file_read(argv[1], &file, &error) != 0) {
        fprintf(stderr, "leana-verify: %s: %s\n", argv[1], error);
        return EXIT_USAGE_OR_IO;
    }
    int exit_code = verify(&file);
    free(file.bytes);
    return exit_code;
}
