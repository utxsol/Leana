#include "input_file.h"

#include <errno.h>
#include <fcntl.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <unistd.h>

/* Reads until `length` bytes or end of file. Returns the count, or -1 with errno set. */
static ssize_t read_up_to(int descriptor, uint8_t *target, size_t length)
{
    size_t filled = 0;
    while (filled < length) {
        ssize_t count = read(descriptor, target + filled, length - filled);
        if (count == 0) {
            break;
        }
        if (count > 0) {
            filled += (size_t)count;
        } else if (errno != EINTR) {
            return -1;
        }
    }
    return (ssize_t)filled;
}

static int regular_file_size(int descriptor, size_t limit, size_t *size, const char **error)
{
    struct stat status;
    if (fstat(descriptor, &status) != 0) {
        *error = strerror(errno);
        return -1;
    }
    if (!S_ISREG(status.st_mode)) {
        *error = "not a regular file";
        return -1;
    }
    uintmax_t length = (uintmax_t)status.st_size;
    *size = length > limit ? limit : (size_t)length;
    return 0;
}

/* Fills `file` with exactly `expected` bytes. One spare byte shows whether the file has grown since
   its size was taken; a file cut off at the read limit is expected to have more. */
static int read_exactly(int descriptor, size_t limit, size_t expected, struct input_file *file,
                        const char **error)
{
    uint8_t spare;
    ssize_t count = read_up_to(descriptor, file->bytes, expected);
    ssize_t extra = count < 0 ? -1 : read_up_to(descriptor, &spare, sizeof spare);
    if (count < 0 || extra < 0) {
        *error = strerror(errno);
        return -1;
    }
    if ((size_t)count != expected || (extra != 0 && expected != limit)) {
        *error = "the file changed while it was being read";
        return -1;
    }
    file->length = expected;
    return 0;
}

static int read_descriptor(int descriptor, size_t limit, struct input_file *file,
                           const char **error)
{
    size_t size;
    if (regular_file_size(descriptor, limit, &size, error) != 0) {
        return -1;
    }
    /* The exact size lets a sanitizer see any read past the end. The kernel needs a non-null
       pointer even for an empty file. */
    file->bytes = malloc(size == 0 ? 1 : size);
    if (file->bytes == NULL) {
        *error = "out of memory";
        return -1;
    }
    if (read_exactly(descriptor, limit, size, file, error) != 0) {
        free(file->bytes);
        file->bytes = NULL;
        return -1;
    }
    return 0;
}

int input_file_read(const char *path, size_t limit, struct input_file *file, const char **error)
{
    /* O_NONBLOCK keeps a FIFO from blocking the open; it has no effect on regular files. */
    int descriptor = open(path, O_RDONLY | O_CLOEXEC | O_NOCTTY | O_NONBLOCK);
    if (descriptor < 0) {
        *error = strerror(errno);
        return -1;
    }
    int outcome = read_descriptor(descriptor, limit, file, error);
    close(descriptor);
    return outcome;
}
