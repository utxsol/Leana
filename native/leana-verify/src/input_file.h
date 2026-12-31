/* Bounded reading of an untrusted input file. */
#ifndef LEANA_VERIFY_INPUT_FILE_H
#define LEANA_VERIFY_INPUT_FILE_H

#include <stddef.h>
#include <stdint.h>

/* Length of a certificate whose four sections all sit at their ceilings (.kcert.md section 2). */
#define KCERT_MAX_BYTES ((size_t)42991680)

/* A longer file is read only up to this length. Stage 1 rejects it either way, and with the same
   code: every check before the exact-size check reads only the header, and after the ceiling
   checks no header can declare more than KCERT_MAX_BYTES, so this prefix is a size mismatch too. */
#define KCERT_READ_LIMIT (KCERT_MAX_BYTES + 4)

struct input_file {
    uint8_t *bytes;
    size_t length;
};

/* Reads a regular file, or its first `limit` bytes if it is longer. Returns 0, or a message on
   failure through `error` and -1. On success the caller releases `file->bytes` with free(). */
int input_file_read(const char *path, size_t limit, struct input_file *file, const char **error);

#endif
