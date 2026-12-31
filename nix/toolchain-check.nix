{
  stdenvNoCC,
  jq,
  toolchain,
  litesvm,
  agaveVersion,
  globalJson,
}:
stdenvNoCC.mkDerivation {
  name = "leana-toolchain-check";
  src = ./smoke;
  nativeBuildInputs = toolchain ++ [ jq ];

  buildPhase = ''
    runHook preBuild
    export HOME=$TMPDIR DOTNET_CLI_TELEMETRY_OPTOUT=1

    test "$(dotnet --version)" = "$(jq -r .sdk.version ${globalJson})"
    litesvmAgave=$(grep -A1 '^name = "solana-program-runtime"$' ${litesvm}/Cargo.lock | sed -n 's/^version = "\(.*\)"$/\1/p')
    test "$litesvmAgave" = "${agaveVersion}"

    fstar.exe -c --cache_dir cache --report_assumes error --quake 3 --fuel 0 --ifuel 0 --z3rlimit 5 Smoke.fst
    fstar.exe --cache_dir cache --codegen C --custard_entry_module Smoke Smoke.fst -o Smoke.c
    fstar.exe --cache_dir cache --codegen FSharp --custard_entry_module Smoke Smoke.fst -o Smoke.fs
    clang -std=c11 -Wall -Wextra -Werror -fsanitize=address,undefined -shared -fPIC Smoke.c -o libsmoke.so
    clang -std=c11 -Wall -Wextra -Werror -fuse-ld=lld -shared -fPIC Smoke.c -o libsmoke.so

    status=0
    cadical -q --lrat unsat.cnf proof.lrat || status=$?
    test "$status" -eq 20
    test -s proof.lrat
    test "$(echo '(set-logic QF_BV)(assert (distinct #b1 #b1))(check-sat)' | cvc5 --lang smt2)" = unsat

    echo 'long entrypoint(void) { return 0; }' > program.c
    sbpf-clang --target=sbpfv3-solana-solana -O2 -c program.c -o program.o
    sbpf-llvm-readelf -h program.o | grep -q EM_BPF
    runHook postBuild
  '';

  installPhase = "touch $out";
}
