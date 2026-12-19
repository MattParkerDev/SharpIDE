# SharpIDE is a .NET IDE built on Godot 4.8 ("mono"/C# edition) with a
# Photino (WebKitGTK) based alternative shell. Upstream's toolchain is:
#
#   - .NET SDK 11.0.100            (global.json, rollForward latestFeature)
#   - Godot 4.8-stable             (Godot.NET.Sdk/4.8.0, project.godot)
#   - NuGet feeds from nuget.config (restored online; the repo ships no
#     packages.lock.json, so packaging the IDE hermetically is not possible
#     without first generating a lock file)
#
# This flake therefore provides the faithful *development environment*:
#
#   nix develop            -> Godot 4.8 mono editor + .NET SDK 11 (default)
#   nix develop .#godot    -> same
#   nix develop .#photino  -> .NET 11 + WebKitGTK stack for the Photino shell
#   nix run .#godot        -> launch the Godot 4.8 mono editor directly
#
# Inside the default shell, building/running mirrors CONTRIBUTING.md and CI:
#
#   dotnet build SharpIDE.slnx
#   godot --headless --export-release Linux --project src/SharpIDE.Godot/project.godot
#   godot src/SharpIDE.Godot/project.godot   # open/run the IDE
#
# Godot's export templates are symlinked into an XDG data dir *inside the
# checkout* (same trick nixpkgs' own godot tests use), so
# `--export-release` works without touching $HOME. Consider adding
# .godot-data/, .godot-config/ and .godot-cache/ to .gitignore.

{
  description = "Development environment for SharpIDE (.NET 11 + Godot 4.8 mono)";

  inputs = {
    # Pinned to a nixpkgs master revision carrying godot_4_8(-mono) and the .NET 11 SDK
    nixpkgs.url = "github:NixOS/nixpkgs/cedfe51f8955fc67efb9626810b7e0f79a49ad1b";
    aspire = {
      url = "github:microsoft/aspire/v13.6.5";
      inputs.nixpkgs.follows = "nixpkgs";
    };
  };

  outputs =
    {
      self,
      nixpkgs,
      aspire,
    }:
    let
      systems = [
        "x86_64-linux"
        "aarch64-linux"
      ];

      forAllSystems = nixpkgs.lib.genAttrs systems;

      # Build the system-specific values once, then expose them under the
      # standard flake output namespaces (devShells and packages).
      perSystem = forAllSystems (
        system:
        let
          pkgs = import nixpkgs { inherit system; };

          dotnet-sdk = pkgs.dotnet-sdk_11;
          godot-mono = pkgs.godot_4_8-mono.override { useDotnetFromEnv = true; };
          godot-export-templates = godot-mono.export-templates-bin;

          godot =
            pkgs.runCommand "godot"
              {
                nativeBuildInputs = [ pkgs.makeWrapper ];
                meta = {
                  mainProgram = "godot";
                  inherit (godot-mono.meta) description homepage license;
                };
              }
              ''
                mkdir -p "$out/bin"
                makeWrapper "${godot-mono}/bin/godot-mono" "$out/bin/godot" \
                  --set DOTNET_ROOT "${dotnet-sdk}/share/dotnet" \
                  --prefix PATH:"${dotnet-sdk}/bin"
              '';

          # --- Godot editor shell (default) --------------------------------------
          godotShell = pkgs.mkShell {
            name = "sharpide-godot";

            packages = [
              godot
              dotnet-sdk
              aspire.packages.${system}.aspire-cli
            ];

            # Godot resolves export templates via
            # $XDG_DATA_HOME/godot/export_templates/<full-version>/
            # Symlinking the whole templates dir (the pattern nixpkgs' godot
            # tests use) picks up the exact version subdir ("4.8.stable.mono")
            # without hardcoding it. XDG dirs live inside the checkout so
            # nothing leaks into the user's real HOME.
            shellHook = ''
              export XDG_DATA_HOME="$PWD/.godot-data"
              export XDG_CONFIG_HOME="$PWD/.godot-config"
              export XDG_CACHE_HOME="$PWD/.godot-cache"
              mkdir -p "$XDG_DATA_HOME/godot"
              ln -sfn "${godot-export-templates}/share/godot/export_templates" \
                "$XDG_DATA_HOME/godot/export_templates"

              export DOTNET_CLI_TELEMETRY_OPTOUT=1
              export DOTNET_NOLOGO=1
              export DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
              export DOTNET_ROOT="${dotnet-sdk}/share/dotnet"

              echo "SharpIDE dev shell: Godot 4.8 mono + .NET $(dotnet --version)"
              echo "  godot --version   # editor is on PATH"
              echo "  godot src/SharpIDE.Godot/project.godot   # open the IDE project"
              echo "  godot --headless --export-release Linux --project src/SharpIDE.Godot/project.godot"
            '';
          };

          # --- Photino (WebKitGTK) shell -----------------------------------------
          photinoShell = pkgs.mkShell {
            name = "sharpide-photino";

            packages = [
              dotnet-sdk
              pkgs.gtk3
              pkgs.webkitgtk_4_1
              pkgs.libnotify
              pkgs.glib
              pkgs.glib-networking
              pkgs.gsettings-desktop-schemas
              pkgs.pkg-config
            ];

            DOTNET_ROOT = "${dotnet-sdk}/share/dotnet";

            shellHook = ''
              export DOTNET_CLI_TELEMETRY_OPTOUT=1
              export DOTNET_NOLOGO=1
              export DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
              export GIO_EXTRA_MODULES="${pkgs.glib-networking}/lib/gio/modules"
              export XDG_DATA_DIRS="${pkgs.gsettings-desktop-schemas}/share:$XDG_DATA_DIRS"
              export LD_LIBRARY_PATH="${
                pkgs.lib.makeLibraryPath [
                  pkgs.gtk3
                  pkgs.webkitgtk_4_1
                  pkgs.libnotify
                ]
              }''${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
              echo "SharpIDE Photino dev shell: .NET $(dotnet --version) + WebKitGTK"
              echo "  dotnet publish ./src/SharpIDE.Photino/SharpIDE.Photino.csproj -c Release"
            '';
          };
        in
        {
          devShells = {
            default = godotShell;
            godot = godotShell;
            photino = photinoShell;
          };

          # Reusable from other flakes / CI:
          # nix shell .#dotnet-sdk  |  nix run .#godot
          packages = {
            inherit dotnet-sdk;
            inherit godot;
            godot-mono = godot-mono;
            godot-export-templates = godot-export-templates;
          };
        }
      );
    in
    {
      devShells = nixpkgs.lib.mapAttrs (_: systemOutputs: systemOutputs.devShells) perSystem;
      packages = nixpkgs.lib.mapAttrs (_: systemOutputs: systemOutputs.packages) perSystem;
    };
}
