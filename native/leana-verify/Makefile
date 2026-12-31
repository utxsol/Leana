# leana-verify needs the C sources of a kernel. Until the extracted kernel is available there is no
# default, and only the tests supply one (tests/stub_kernel.c, which verifies nothing).
#
#   make check                                run the tool's tests against the stub kernel
#   make leana-verify KERNEL_SOURCES="..."    build the tool with a real kernel
#   make stub-kernel                          build the stub as a shared library for host tests

CC := clang
OUT ?= obj
KERNEL_SOURCES ?=

SOURCES := src/leana_verify.c src/kcert_file.c src/kernel_status.c
HEADERS := $(wildcard src/*.h)
STUB := tests/stub_kernel.c

STRICT := -std=c11 -Wall -Wextra -Werror
OWN_CODE := $(STRICT) -Wpedantic -Wconversion -Wshadow -Wstrict-prototypes -D_POSIX_C_SOURCE=200809L
RELEASE := -O2 -fPIE -fstack-protector-strong -pie -Wl,-z,relro,-z,now
SANITIZE := -O1 -g -fno-omit-frame-pointer -fsanitize=address,undefined -fno-sanitize-recover=all

.PHONY: check leana-verify stub-kernel clean

leana-verify: $(OUT)/leana-verify

stub-kernel: $(OUT)/libleana_stub_kernel.so

check: $(OUT)/stub-verify $(OUT)/stub-verify-sanitized
	bash tests/run-tests.sh $(OUT)/stub-verify
	bash tests/run-tests.sh $(OUT)/stub-verify-sanitized

$(OUT):
	mkdir -p $@

$(OUT)/leana-verify: $(SOURCES) $(HEADERS) $(KERNEL_SOURCES) | $(OUT)
	$(if $(KERNEL_SOURCES),,$(error KERNEL_SOURCES is empty: name the extracted kernel sources))
	$(CC) $(STRICT) -D_POSIX_C_SOURCE=200809L $(RELEASE) $(SOURCES) $(KERNEL_SOURCES) -o $@

$(OUT)/stub-verify: $(SOURCES) $(HEADERS) $(STUB) | $(OUT)
	$(CC) $(OWN_CODE) $(RELEASE) $(SOURCES) $(STUB) -o $@

$(OUT)/stub-verify-sanitized: $(SOURCES) $(HEADERS) $(STUB) | $(OUT)
	$(CC) $(OWN_CODE) $(SANITIZE) $(SOURCES) $(STUB) -o $@

$(OUT)/libleana_stub_kernel.so: $(STUB) src/kernel_abi.h | $(OUT)
	$(CC) $(OWN_CODE) -O2 -fPIC -shared $(STUB) -o $@

clean:
	rm -rf $(OUT)
