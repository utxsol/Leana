#include "elf_binding.h"

#include "little_endian.h"

#include <string.h>

#define FILE_HEADER_BYTES 64
#define PROGRAM_HEADER_BYTES 56
#define INSTRUCTION_BYTES 8

#define E_MACHINE_OFFSET 0x12
#define E_VERSION_OFFSET 0x14
#define E_ENTRY_OFFSET 0x18
#define E_PHOFF_OFFSET 0x20
#define E_FLAGS_OFFSET 0x30
#define E_EHSIZE_OFFSET 0x34
#define E_PHENTSIZE_OFFSET 0x36
#define E_PHNUM_OFFSET 0x38

#define EM_BPF 247
#define EV_CURRENT 1
#define SBPF_V3_FLAGS 3

#define P_TYPE_OFFSET 0x00
#define P_FLAGS_OFFSET 0x04
#define P_OFFSET_OFFSET 0x08
#define P_VADDR_OFFSET 0x10
#define P_PADDR_OFFSET 0x18
#define P_FILESZ_OFFSET 0x20
#define P_MEMSZ_OFFSET 0x28

#define PT_LOAD 1
#define PF_X 1
#define PF_R 4

#define RODATA_ADDRESS UINT64_C(0)
#define TEXT_ADDRESS UINT64_C(0x100000000)
#define NULL_GUARD_BYTES 8
#define RODATA_MIN_BYTES 16

/* e_ident: magic, ELFCLASS64, ELFDATA2LSB, EV_CURRENT, ELFOSABI_NONE and zeros. */
static const uint8_t IDENTIFICATION[16] = {0x7F, 'E', 'L', 'F', 2, 1, 1};

struct segment {
    uint32_t flags;
    uint64_t address;
    size_t offset;
    size_t length;
};

/* e_type and the section header fields are left alone: section 2 lists them as not checked. */
static const char *check_file_header(const uint8_t *file, uint16_t segments, uint64_t entry)
{
    if (memcmp(file, IDENTIFICATION, sizeof IDENTIFICATION) != 0) {
        return "e_ident is not that of a canonical 64-bit little-endian file";
    }
    if (load_le16(file + E_MACHINE_OFFSET) != EM_BPF) {
        return "e_machine is not EM_BPF";
    }
    if (load_le32(file + E_VERSION_OFFSET) != EV_CURRENT) {
        return "e_version is not EV_CURRENT";
    }
    if (load_le32(file + E_FLAGS_OFFSET) != SBPF_V3_FLAGS) {
        return "e_flags is not sBPF v3";
    }
    if (load_le64(file + E_PHOFF_OFFSET) != FILE_HEADER_BYTES ||
        load_le16(file + E_EHSIZE_OFFSET) != FILE_HEADER_BYTES ||
        load_le16(file + E_PHENTSIZE_OFFSET) != PROGRAM_HEADER_BYTES) {
        return "the program header table is not in its fixed place";
    }
    if (load_le16(file + E_PHNUM_OFFSET) != segments) {
        return "e_phnum does not match the certificate's segments";
    }
    if (load_le64(file + E_ENTRY_OFFSET) != entry) {
        return "e_entry does not match entrypoint_pc";
    }
    return NULL;
}

static const char *check_program_header(const uint8_t *header, const struct segment *expected)
{
    if (load_le32(header + P_TYPE_OFFSET) != PT_LOAD) {
        return "a program header is not PT_LOAD";
    }
    if (load_le32(header + P_FLAGS_OFFSET) != expected->flags) {
        return "a segment has the wrong permissions or order";
    }
    if (load_le64(header + P_OFFSET_OFFSET) != expected->offset) {
        return "a segment is not in its contiguous place";
    }
    if (load_le64(header + P_VADDR_OFFSET) != expected->address ||
        load_le64(header + P_PADDR_OFFSET) != expected->address) {
        return "a segment has the wrong address";
    }
    if (load_le64(header + P_FILESZ_OFFSET) != expected->length ||
        load_le64(header + P_MEMSZ_OFFSET) != expected->length) {
        return "a segment's size does not match the certificate";
    }
    return NULL;
}

static const char *check_rodata(const uint8_t *rodata, const struct sbpf_section *section)
{
    static const uint8_t guard[NULL_GUARD_BYTES] = {0};
    if (section->rodata_bytes < RODATA_MIN_BYTES || section->rodata_bytes % INSTRUCTION_BYTES != 0) {
        return ".rodata is shorter than 16 bytes or not a multiple of 8";
    }
    if (memcmp(rodata, guard, sizeof guard) != 0) {
        return "the .rodata null guard is not zero";
    }
    if (!sbpf_section_rodata_equals(section, rodata)) {
        return ".rodata differs from the RODATA_DATA records";
    }
    return NULL;
}

static const char *check_rodata_segment(const uint8_t *file, const struct sbpf_section *section,
                                        const struct segment *rodata)
{
    const char *fault = check_program_header(file + FILE_HEADER_BYTES, rodata);
    return fault != NULL ? fault : check_rodata(file + rodata->offset, section);
}

static const char *check_text_segment(const uint8_t *file, const uint8_t *header,
                                      const struct sbpf_section *section,
                                      const struct segment *text)
{
    const char *fault = check_program_header(header, text);
    if (fault == NULL && memcmp(file + text->offset, section->text, text->length) != 0) {
        fault = ".text differs from Section 4";
    }
    return fault;
}

const char *elf_binding_check(const struct input_file *program, const struct sbpf_section *section)
{
    const uint8_t *file = program->bytes;
    uint16_t segments = section->rodata_bytes > 0 ? 2 : 1;
    size_t first = FILE_HEADER_BYTES + (size_t)segments * PROGRAM_HEADER_BYTES;
    struct segment rodata = {PF_R, RODATA_ADDRESS, first, section->rodata_bytes};
    struct segment text = {PF_X, TEXT_ADDRESS, first + section->rodata_bytes, section->text_bytes};

    if (program->length < first) {
        return "the file is too short for its headers";
    }
    uint64_t entry = TEXT_ADDRESS + section->entrypoint_pc * INSTRUCTION_BYTES;
    const char *fault = check_file_header(file, segments, entry);
    if (fault == NULL && program->length != text.offset + text.length) {
        fault = "the file's length does not match the certificate's segments";
    }
    if (fault == NULL && segments == 2) {
        fault = check_rodata_segment(file, section, &rodata);
    }
    if (fault != NULL) {
        return fault;
    }
    const uint8_t *text_header = file + first - PROGRAM_HEADER_BYTES;
    return check_text_segment(file, text_header, section, &text);
}
