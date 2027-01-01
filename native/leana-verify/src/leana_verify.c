/* leana-verify: checks one .kcert file with the extracted kernel and, if a .so is given, that it is
   the program the certificate describes. */
#include "elf_binding.h"
#include "input_file.h"
#include "kernel_abi.h"
#include "kernel_call.h"
#include "kernel_status.h"

#include <inttypes.h>
#include <stdio.h>
#include <stdlib.h>

/* The step succeeded and the run goes on. Every other value is the exit code to leave with. */
#define CONTINUE 0

static int report_success(const char *program_path)
{
    printf("0x0000 OK_VERIFIED: Stages 1 to 4 passed.\n");
    if (program_path != NULL) {
        printf("ELF BINDING: %s is exactly the program in the certificate.\n", program_path);
    }
    printf("NOT CHECKED: Stage 5 (typechecking, linearity, goal binding) and Stage 6 (sBPF sandbox "
           "and lowering). This is not a full verification, and the program is not certified.\n");
    /* Without this text on screen, exit code 0 would claim too much. */
    if (fflush(stdout) != 0) {
        fprintf(stderr, "leana-verify: cannot write the result\n");
        return EXIT_USAGE_OR_IO;
    }
    return EXIT_VERIFIED;
}

static int read_input(const char *path, size_t limit, struct input_file *file)
{
    const char *error;
    if (input_file_read(path, limit, file, &error) != 0) {
        fprintf(stderr, "leana-verify: %s: %s\n", path, error);
        return EXIT_USAGE_OR_IO;
    }
    return CONTINUE;
}

static int check_certificate(const struct input_file *file)
{
    uint32_t words = kernel_call_scratch_words(file);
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
    return status == KERNEL_STATUS_OK ? CONTINUE : kernel_call_report_rejection(status);
}

static int check_program(const struct input_file *certificate, const char *program_path)
{
    struct input_file program;
    int exit_code = read_input(program_path, PROGRAM_READ_LIMIT, &program);
    if (exit_code != CONTINUE) {
        return exit_code;
    }
    struct sbpf_section section;
    const char *fault = sbpf_section_find(certificate, &section);
    if (fault == NULL) {
        fault = elf_binding_check(&program, &section);
    }
    free(program.bytes);
    if (fault != NULL) {
        fprintf(stderr, "leana-verify: ELF binding failed: %s: %s\n", program_path, fault);
        return EXIT_ELF_BINDING;
    }
    return CONTINUE;
}

static int verify(const struct input_file *certificate, const char *program_path)
{
    int exit_code = check_certificate(certificate);
    if (exit_code == CONTINUE && program_path != NULL) {
        exit_code = check_program(certificate, program_path);
    }
    return exit_code == CONTINUE ? report_success(program_path) : exit_code;
}

int main(int argc, char **argv)
{
    if (argc != 2 && argc != 3) {
        fprintf(stderr, "usage: leana-verify <file.kcert> [<program.so>]\n");
        return EXIT_USAGE_OR_IO;
    }
    struct input_file certificate;
    int exit_code = read_input(argv[1], KCERT_READ_LIMIT, &certificate);
    if (exit_code != CONTINUE) {
        return exit_code;
    }
    exit_code = verify(&certificate, argc == 3 ? argv[2] : NULL);
    free(certificate.bytes);
    return exit_code;
}
