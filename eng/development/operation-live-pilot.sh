#!/usr/bin/env bash
# Opt-in Linux pilot. Never runs the installed Haven or edits the checkout.
set -euo pipefail
umask 077
owner_home=$HOME
# The retained Linux x64 runtime is opt-in at packaging, not inherited from
# the caller. The app still verifies the manifest's complete engine inventory.
chromium_rel=engines/chromium/runtime-manifest.json
chromium_manifest_sha=edc4a0a8f29cc9d57f708bac52e78c0dac6c32b7e8bcf969d2c43dcc07921c13
pinned_chromium_manifest() {
    [[ -f "$1" && ! -L "$1" ]] &&
        [[ "$(sha256sum <"$1")" == "$chromium_manifest_sha  -" ]]
}
repo=$(git -C "$(dirname -- "$0")" rev-parse --show-toplevel)
# These Home surfaces are loose CUI files loaded from AppContext.BaseDirectory.
# Check Git blobs, not the current worktree or copy mtimes. Assembly ownership
# and native visual acceptance are separate parts of the release check.
verify_home_cui_assets() {
    local stage=$1 revision=$2 name asset
    [[ "$revision" =~ ^[0-9a-f]{40}$ ]] &&
        git -C "$repo" cat-file -e "$revision^{commit}" 2>/dev/null ||
        { printf >&2 'Expected an exact tracked preview commit.\n'; return 2; }
    if [[ -e "$stage/preview-source-commit.txt" || -L "$stage/preview-source-commit.txt" ]]; then
        [[ -f "$stage/preview-source-commit.txt" && ! -L "$stage/preview-source-commit.txt" &&
            "$(cat "$stage/preview-source-commit.txt")" == "$revision" ]] ||
            { printf >&2 'The preview stamp does not match the requested commit.\n'; return 2; }
    fi
    for name in Home.cui ModelPicker.cui Onboarding.cui; do
        asset="$stage/UI/$name"
        if [[ -L "$stage/UI" || ! -f "$asset" || -L "$asset" ]] ||
            ! git -C "$repo" cat-file blob "$revision:9to1 Workspace/Home/UI/$name" 2>/dev/null | cmp -s - "$asset"; then
            printf >&2 'Preview UI/%s does not match commit %.12s. Rebuild from that commit into a fresh publish directory.\n' "$name" "$revision"
            return 2
        fi
    done
}
# Read-only preflight, usable before recording the stamp or promoting the build.
if [[ "${1:-}" == verify-assets ]]; then
    [[ $# -eq 3 ]] || { printf >&2 'Usage: %s verify-assets PUBLISH_DIRECTORY FULL_COMMIT\n' "$0"; exit 2; }
    stage=$(realpath -e -- "$2")
    verify_home_cui_assets "$stage" "$3"
    python3 -B - "$stage" <<'PRIVATE_HUD'
import sys
from pathlib import Path
stage = Path(sys.argv[1])
assembly = stage / "Haven.Infrastructure.dll"
stamp = stage / "preview-source-commit.txt"
# CLI user-string literals are UTF-16 in a stock image. These exact
# NUL-terminated UTF-8 metadata names exist only for embedded test resources.
fixture = b"Haven.Infrastructure.Games.HudPrivateFixture.spki\0"
if stage.name.startswith("hud-generic-fixture-stage-") or (stamp.is_file() and stamp.read_bytes().startswith(b"PRIVATE-GENERIC-HUD-FIXTURE")) or (assembly.is_file() and fixture in assembly.read_bytes()):
    sys.exit("The private Games HUD fixture authority cannot pass stock preview verification.")
PRIVATE_HUD
    printf 'Verified three loose Home CUI assets for %.12s.\n' "$3"
    exit 0
fi
base="${XDG_STATE_HOME:-$owner_home/.local/state}/9to1-live-pilot"
profile="$base/profile"
dedicated_root="$base/files"
legacy_root="$profile/home/9to1Files"
documents="$profile/home/Documents"
default_root="$documents/9to1"
for folder in "$base" "$dedicated_root" "$profile" "$profile/home" "$documents" "$default_root" "$legacy_root"; do
    if [[ -L "$folder" ]]; then
        printf >&2 'The pilot folders must not be symbolic links. No files were changed.\n'
        exit 2
    fi
done
relative='9to1 Workspace/Dev/UI/DeveloperLanding.cui'
mkdir -p -- "$profile"/{home,config,data,cache}
is_files_workspace() {
    [[ -f "$1/.9to1-files/drive.json" &&
        ( -d "$1/Boards" || -d "$1/Apps/Boards" ) ]]
}
root="$default_root"
configured=""
for candidate in "$default_root" "$legacy_root" "$dedicated_root"; do
    if is_files_workspace "$candidate"; then
        if [[ -n "$configured" ]]; then
            printf >&2 'Multiple pilot Files folders are configured. None was selected automatically.\n'
            exit 2
        fi
        configured="$candidate"
    fi
done
if [[ -n "$configured" ]]; then root="$configured"; fi
mkdir -p -- "$root"
project="$root/9to1-live-check"
case "${1:-paths}" in
    paths)
        printf 'Files workspace: %s\nBuild project: %s\nSource in Build: %s\n' "$root" "$project" "$relative"
        ;;
    seed)
        if [[ -e "$project" || -L "$project" ]]; then
            printf >&2 'Pilot project already exists. It was not changed.\n'
            exit 2
        fi
        if ! is_files_workspace "$root"; then
            printf >&2 'Select the pilot Files workspace through Haven first, then run seed.\n'
            exit 2
        fi
        staging=$(mktemp -d "$base/seed.XXXXXXXX")
        git -C "$repo" archive HEAD '9to1 Workspace/Dev/UI' | tar -x -C "$staging"
        # If another seed opens the project before us, leave both copies intact.
        mv -T --no-clobber -- "$staging" "$project"
        if [[ -e "$staging" ]]; then
            printf >&2 'Pilot project already exists. New files were preserved separately at %s.\n' "$staging"
            exit 2
        fi
        printf 'Seeded the current tracked CUI sources. Open %s in Build.\n' "$project"
        ;;
    stage-chromium)
        [[ $# -eq 3 ]] || { printf >&2 'Usage: %s stage-chromium /path/to/unstamped-publish /path/to/verified-runtime-manifest.json\n' "$0"; exit 2; }
        stage=$(realpath -e -- "$2")
        manifest=$(realpath -e -- "$3")
        [[ -x "$stage/Haven" && -f "$stage/Haven.deps.json" && ! -e "$stage/preview-source-commit.txt" ]] ||
            { printf >&2 'Expected an unstamped private publish. No runtime files were changed.\n'; exit 2; }
        [[ ! -L "$3" && "$(basename -- "$manifest")" == runtime-manifest.json ]] && pinned_chromium_manifest "$manifest" ||
            { printf >&2 'This Chromium manifest does not match the pinned Linux x64 runtime.\n'; exit 2; }
        donor=$(dirname -- "$manifest")
        [[ -x "$donor/chrome-linux64/chrome" && ! -L "$donor/chrome-linux64" && ! -L "$stage/engines" &&
            ! -e "$stage/engines/chromium" && ! -L "$stage/engines/chromium" ]] ||
            { printf >&2 'The pinned engine is missing or the destination is already occupied.\n'; exit 2; }
        mkdir -p -- "$stage/engines"
        staging=$(mktemp -d "$stage/engines/.chromium.XXXXXXXX")
        cp -a --reflink=auto -- "$manifest" "$donor/chrome-linux64" "$staging/"
        mv -T --no-clobber -- "$staging" "$stage/engines/chromium"
        [[ ! -e "$staging" ]] || { printf >&2 'The destination changed. The prepared copy was kept separate.\n'; exit 2; }
        ;;
    launch)
        [[ $# -eq 2 || ( $# -eq 3 && "${3:-}" == --safe-mode ) ]] || { printf >&2 'Usage: %s launch /path/to/opt-in-publish [--safe-mode]\n' "$0"; exit 2; }
        launch_args=()
        if [[ "${3:-}" == --safe-mode ]]; then
            launch_args=(--safe-mode)
        fi
        [[ -n "${DISPLAY:-}${WAYLAND_DISPLAY:-}" ]] || { printf >&2 'Run this from a graphical desktop terminal.\n'; exit 2; }
        stage=$(realpath -e -- "$2")
        [[ -x "$stage/Haven" && -f "$stage/Haven.deps.json" ]] || { printf >&2 'Expected a verified opt-in Haven publish, not the installed application.\n'; exit 2; }
        stamp="$stage/preview-source-commit.txt"
        if [[ -e "$stamp" || -L "$stamp" ]]; then
            [[ -f "$stamp" && ! -L "$stamp" ]] ||
                { printf >&2 'Invalid preview source stamp.\n'; exit 2; }
            verify_home_cui_assets "$stage" "$(cat "$stamp")"
        fi
        [[ -d "$owner_home/.dotnet" ]] || { printf >&2 'The local .NET runtime at ~/.dotnet is unavailable.\n'; exit 2; }
        exec 9>"$base/session.lock"
        flock -n 9 || { printf >&2 'A pilot is already open for this profile.\n'; exit 2; }
        cd -- "$stage"
        chromium_env=()
        # Keep the disposable HOME isolated. Pass only the owner's selected
        # UE6 checkout or the existing owner-controlled 9to1 development install.
        engine="${NINE_TO_ONE_UE6_ROOT:-$owner_home/Documents/GitHub/9to1-games-unreal}"
        if [[ -n "${NINE_TO_ONE_UE6_ROOT:-}" || ( -d "$engine" && -O "$engine" && ! -L "$engine" &&
              -f "$engine/Engine/Binaries/Linux/UnrealEditor" && -O "$engine/Engine/Binaries/Linux/UnrealEditor" &&
              ! -L "$engine/Engine/Binaries/Linux/UnrealEditor" ) ]]; then
            chromium_env+=( "NINE_TO_ONE_UE6_ROOT=$engine" )
        fi
        # Opt in to bounded protocol diagnostics without inheriting other host settings.
        if [[ "${AVALONIA_X11_TRACE_DND:-}" == 1 ]]; then
            chromium_env+=( AVALONIA_X11_TRACE_DND=1 )
        fi
        # A pilot can be pointed at a dedicated, explicitly selected local
        # PipeWire session, independent of the account and model runtime.
        if [[ -n "${HAVEN_PILOT_AUDIO_DIR:-}" ]]; then
            audio="${HAVEN_PILOT_AUDIO_DIR}"
            [[ "$audio" = /* && -d "$audio" && -O "$audio" && ! -L "$audio" &&
                "$(stat -c %a "$audio")" = 700 && -S "$audio/pipewire-0" && -O "$audio/pipewire-0" ]] ||
                { printf >&2 'Private pilot audio session unavailable.\n'; exit 2; }
            chromium_env+=( "PIPEWIRE_RUNTIME_DIR=$audio" "PIPEWIRE_REMOTE=pipewire-0" )
        fi
        if pinned_chromium_manifest "$stage/$chromium_rel"; then
            chromium_env+=( "HAVEN_CHROMIUM_RUNTIME_MANIFEST=$stage/$chromium_rel" )
        fi
        # Keep normal input/display access but do not inherit provider keys or the regular Home profile.
        exec env -i PATH=/usr/bin:/bin LANG="${LANG:-C.UTF-8}"             HOME="$profile/home" XDG_CONFIG_HOME="$profile/config" XDG_DATA_HOME="$profile/data" XDG_CACHE_HOME="$profile/cache"             XDG_RUNTIME_DIR="${XDG_RUNTIME_DIR:-}" DISPLAY="${DISPLAY:-}" WAYLAND_DISPLAY="${WAYLAND_DISPLAY:-}"             XAUTHORITY="${XAUTHORITY:-$owner_home/.Xauthority}" DBUS_SESSION_BUS_ADDRESS="unix:path=$base/no-host-session-bus"             DOTNET_ROOT="$owner_home/.dotnet" HAVEN_OPERATION_LIVE_SOURCE="$project/$relative"             "${chromium_env[@]}"             "$stage/Haven" "${launch_args[@]}"
        ;;
    *)
        printf >&2 'Use paths, seed, stage-chromium, verify-assets, or launch.\n'
        exit 2
        ;;
esac
