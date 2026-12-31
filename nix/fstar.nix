{
  lib,
  stdenvNoCC,
  stdenv,
  fetchurl,
  patchelf,
  gmp,
  zstd,
}:
stdenvNoCC.mkDerivation (finalAttrs: {
  pname = "fstar";
  version = "2026.12.20";

  src = fetchurl {
    url = "https://github.com/FStarLang/FStar/releases/download/v${finalAttrs.version}/fstar-v${finalAttrs.version}-Linux-x86_64.tar.gz";
    sha256 = "332b0cf86a467dc4c1f90ca909fa2cba11f7155ca610d72c96d42329d0e4dcc7";
  };

  nativeBuildInputs = [ patchelf ];
  dontConfigure = true;
  dontBuild = true;
  dontStrip = true;
  dontPatchShebangs = true;

  z3Version = "5.3.0";

  installPhase = ''
    runHook preInstall
    mkdir -p $out
    cp -r . $out
    find $out/lib/fstar -maxdepth 1 -name 'z3-*' ! -name "z3-$z3Version" -exec rm -r {} +
    for exe in $out/bin/fstar.exe $out/bin/krml $out/lib/fstar/z3-$z3Version/bin/z3; do
      patchelf \
        --set-interpreter ${stdenv.cc.bintools.dynamicLinker} \
        --set-rpath ${
          lib.makeLibraryPath [
            stdenv.cc.libc
            stdenv.cc.cc.lib
            gmp
            zstd
          ]
        } "$exe"
    done
    ln -s $out/lib/fstar/z3-$z3Version/bin/z3 $out/bin/z3
    runHook postInstall
  '';
})
