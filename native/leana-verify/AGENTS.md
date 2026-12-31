# leana-verify (C11, trusted)

- This is TCB-02 in `docs/LTCB-AUDIT.md`: keep it small, and add nothing a spec section does not require.
- C11 and libc only, warning-free under `-Wall -Wextra -Werror`, clean under ASan and UBSan. Allocate only bounded file and scratch buffers. Check every length and offset before use.
- Gate: `make -C native/leana-verify check` (plain and sanitized, whole corpus). It needs the extracted kernel in `artifacts/kernel/`.
- Exit codes follow `docs/.kcert.md` section 7. Exit code 0 today means Stages 1-4 only, and the output must keep saying so.
