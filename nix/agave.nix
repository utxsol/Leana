{
  lib,
  stdenvNoCC,
  stdenv,
  fetchurl,
  patchelf,
  bzip2,
  systemdLibs,
}:
stdenvNoCC.mkDerivation (finalAttrs: {
  pname = "agave";
  version = "4.3.2";

  src = fetchurl {
    url = "https://github.com/anza-xyz/agave/releases/download/v${finalAttrs.version}/solana-release-x86_64-unknown-linux-gnu.tar.bz2";
    sha256 = "5c9599d7fa397375df69d58e8d4f550ee45463dd6d1ecad9e5a1f053ce8e0933";
  };

  nativeBuildInputs = [
    patchelf
    bzip2
  ];
  dontConfigure = true;
  dontBuild = true;
  dontStrip = true;

  installPhase = ''
    runHook preInstall
    mkdir -p $out/bin
    for name in solana agave-ledger-tool solana-test-validator; do
      install -m755 bin/$name $out/bin/$name
      patchelf \
        --set-interpreter ${stdenv.cc.bintools.dynamicLinker} \
        --set-rpath ${
          lib.makeLibraryPath [
            stdenv.cc.libc
            stdenv.cc.cc.lib
            systemdLibs
          ]
        } $out/bin/$name
    done
    runHook postInstall
  '';
})
