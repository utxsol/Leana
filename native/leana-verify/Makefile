# leana-verify needs the C sources of a kernel. The default is the Custard C11 extraction in
# artifacts/kernel/; the tests of the tool itself still supply the stub, which verifies nothing.
#
#   make check                     run the tool's tests against the stub, the tests of run-corpus.sh,
#                                  then the corpus against the extracted kernel: leana-verify plain
#                                  and sanitized, and libleana_kernel.so sanitized
#   make leana-verify              build the tool with the extracted kernel (the default)
#   make leana-verify-sanitized    build it again under ASan and UBSan
#   make kernel-library            build the extracted kernel as libleana_kernel.so for host tests
#   make kernel-corpus-sanitized   build that library again under ASan and UBSan, with its driver
#   make stub-kernel               build the stub as a shared library for host tests

CC := clang
OUT ?= obj
KERNEL_SOURCES ?= ../../artifacts/kernel/c/kernel.c

SOURCES := src/leana_verify.c src/input_file.c src/kernel_status.c src/kernel_call.c \
  src/sbpf_section.c src/elf_binding.c
DRIVER_SOURCES := tests/kernel_corpus_driver.c src/input_file.c src/kernel_status.c src/kernel_call.c
# The sanitized shared kernel keeps its name, so it has its own directory, beside its driver.
SANITIZED := $(OUT)/sanitized
HEADERS := $(wildcard src/*.h)
STUB := tests/stub_kernel.c
KERNEL_INCLUDE := $(dir $(KERNEL_SOURCES))

STRICT := -std=c11 -Wall -Wextra -Werror
OWN_CODE := $(STRICT) -Wpedantic -Wconversion -Wshadow -Wstrict-prototypes -D_POSIX_C_SOURCE=200809L
RELEASE := -O2 -fPIE -fstack-protector-strong -pie -Wl,-z,relro,-z,now
SANITIZE := -O1 -g -fno-omit-frame-pointer -fsanitize=address,undefined -fno-sanitize-recover=all

.PHONY: check leana-verify leana-verify-sanitized stub-kernel kernel-library kernel-corpus-sanitized clean

leana-verify: $(OUT)/leana-verify

leana-verify-sanitized: $(OUT)/leana-verify-sanitized

stub-kernel: $(OUT)/libleana_stub_kernel.so

kernel-library: $(OUT)/libleana_kernel.so

kernel-corpus-sanitized: $(SANITIZED)/kernel-corpus-driver

check: $(OUT)/stub-verify $(OUT)/stub-verify-sanitized $(OUT)/leana-verify $(OUT)/leana-verify-sanitized \
  $(SANITIZED)/kernel-corpus-driver
	bash tests/run-tests.sh $(OUT)/stub-verify
	bash tests/run-tests.sh $(OUT)/stub-verify-sanitized
	bash tests/test-run-corpus.sh
	bash tests/run-corpus.sh $(OUT)/leana-verify
	bash tests/run-corpus.sh $(OUT)/leana-verify-sanitized
	bash tests/run-corpus.sh --short-scratch $(SANITIZED)/kernel-corpus-driver

$(OUT) $(SANITIZED):
	mkdir -p $@

$(OUT)/leana-verify: $(SOURCES) $(HEADERS) $(KERNEL_SOURCES) | $(OUT)
	$(if $(KERNEL_SOURCES),,$(error KERNEL_SOURCES is empty: name the extracted kernel sources))
	$(CC) $(STRICT) -D_POSIX_C_SOURCE=200809L -I$(KERNEL_INCLUDE) $(RELEASE) $(SOURCES) $(KERNEL_SOURCES) -o $@

$(OUT)/leana-verify-sanitized: $(SOURCES) $(HEADERS) $(KERNEL_SOURCES) | $(OUT)
	$(if $(KERNEL_SOURCES),,$(error KERNEL_SOURCES is empty: name the extracted kernel sources))
	$(CC) $(STRICT) -D_POSIX_C_SOURCE=200809L -I$(KERNEL_INCLUDE) $(SANITIZE) $(SOURCES) $(KERNEL_SOURCES) -o $@

$(OUT)/stub-verify: $(SOURCES) $(HEADERS) $(STUB) | $(OUT)
	$(CC) $(OWN_CODE) $(RELEASE) $(SOURCES) $(STUB) -o $@

$(OUT)/stub-verify-sanitized: $(SOURCES) $(HEADERS) $(STUB) | $(OUT)
	$(CC) $(OWN_CODE) $(SANITIZE) $(SOURCES) $(STUB) -o $@

$(OUT)/libleana_stub_kernel.so: $(STUB) src/kernel_abi.h | $(OUT)
	$(CC) $(OWN_CODE) -O2 -fPIC -shared $(STUB) -o $@

$(OUT)/libleana_kernel.so: $(KERNEL_SOURCES) | $(OUT)
	$(CC) $(STRICT) -O2 -fPIC -shared -I$(KERNEL_INCLUDE) $(KERNEL_SOURCES) -o $@

$(SANITIZED)/libleana_kernel.so: $(KERNEL_SOURCES) | $(SANITIZED)
	$(CC) $(STRICT) $(SANITIZE) -fPIC -shared -I$(KERNEL_INCLUDE) $(KERNEL_SOURCES) -o $@

# The driver finds the library beside itself, whatever the working directory.
$(SANITIZED)/kernel-corpus-driver: $(DRIVER_SOURCES) $(HEADERS) $(SANITIZED)/libleana_kernel.so
	$(CC) $(OWN_CODE) $(SANITIZE) $(DRIVER_SOURCES) -L$(SANITIZED) -lleana_kernel \
	  -Wl,-rpath,'$$ORIGIN' -Wl,--disable-new-dtags -o $@

clean:
	rm -rf $(OUT)
