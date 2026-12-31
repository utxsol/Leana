{
  description = "Leana pinned toolchain";

  inputs = {
    nixpkgs.url = "github:NixOS/nixpkgs/02a9f7a576edafdffba565cbfd9fabf5996e88f6";
    litesvm = {
      url = "github:LiteSVM/litesvm/0e1d068f631a3db7a6eef7745b926d6e9f921ea1";
      flake = false;
    };
  };

  outputs =
    { nixpkgs, litesvm, ... }:
    let
      system = "x86_64-linux";
      pkgs = nixpkgs.legacyPackages.${system};
      llvm = pkgs.llvmPackages_22;
      dotnet = pkgs.dotnetCorePackages.sdk_10_0-bin;

      fstar = pkgs.callPackage ./nix/fstar.nix { };
      agave = pkgs.callPackage ./nix/agave.nix { };
      sbpf-llvm = pkgs.callPackage ./nix/sbpf-llvm.nix { };

      toolchain = [
        fstar
        agave
        sbpf-llvm
        dotnet
        llvm.clang
        llvm.lld
        llvm.llvm
        pkgs.cadical
        pkgs.cvc5
        pkgs.cargo
        pkgs.rustc
        pkgs.gnumake
      ];
    in
    {
      packages.${system} = { inherit fstar agave sbpf-llvm; };

      devShells.${system}.default = pkgs.mkShellNoCC {
        packages = toolchain;
        CC = "clang";
        DOTNET_ROOT = "${dotnet}/share/dotnet";
        DOTNET_CLI_TELEMETRY_OPTOUT = "1";
        DOTNET_NOLOGO = "1";
        LITESVM_SRC = "${litesvm}";
      };

      checks.${system}.toolchain = pkgs.callPackage ./nix/toolchain-check.nix {
        inherit toolchain litesvm;
        agaveVersion = agave.version;
        globalJson = ./global.json;
      };

      formatter.${system} = pkgs.nixfmt;
    };
}
