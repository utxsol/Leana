{
  lib,
  stdenvNoCC,
  stdenv,
  fetchurl,
  patchelf,
  bzip2,
  zlib,
}:
stdenvNoCC.mkDerivation (finalAttrs: {
  pname = "sbpf-llvm";
  version = "1.57";

  src = fetchurl {
    url = "https://github.com/anza-xyz/platform-tools/releases/download/v${finalAttrs.version}/platform-tools-linux-x86_64.tar.bz2";
    sha256 = "b0f7af104adf726fff2a6a09ea2eb2f2d2965c92295f4d7388c08d140e0c2b00";
  };

  nativeBuildInputs = [
    patchelf
    bzip2
  ];
  sourceRoot = ".";
  dontConfigure = true;
  dontBuild = true;
  dontStrip = true;

  # Installed with an sbpf- prefix so it never shadows the AMD64 clang and lld.
  installPhase = ''
    runHook preInstall
    root=$out/libexec/sbpf-llvm
    mkdir -p $root/bin $root/lib $out/bin
    cp -r llvm/lib/clang $root/lib/
    for name in clang-22 lld llc llvm-objdump llvm-readobj; do
      install -m755 llvm/bin/$name $root/bin/$name
      patchelf \
        --set-interpreter ${stdenv.cc.bintools.dynamicLinker} \
        --set-rpath ${
          lib.makeLibraryPath [
            stdenv.cc.libc
            stdenv.cc.cc.lib
            zlib
          ]
        } $root/bin/$name
    done
    ln -s clang-22 $root/bin/clang
    ln -s lld $root/bin/ld.lld
    ln -s llvm-readobj $root/bin/llvm-readelf
    for name in clang ld.lld llc llvm-objdump llvm-readelf; do
      printf '#!%s\nexec %s "$@"\n' ${stdenv.shell} $root/bin/$name > $out/bin/sbpf-$name
      chmod +x $out/bin/sbpf-$name
    done
    runHook postInstall
  '';
})
