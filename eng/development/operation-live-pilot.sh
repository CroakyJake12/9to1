#!/usr/bin/env bash
# Opt-in Linux pilot. Never runs the installed Haven or edits the checkout.
set -euo pipefail
umask 077
owner_home=$HOME
repo=$(git -C "$(dirname -- "$0")" rev-parse --show-toplevel)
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
    launch)
        [[ $# -eq 2 ]] || { printf >&2 'Usage: %s launch /path/to/opt-in-publish\n' "$0"; exit 2; }
        [[ -n "${DISPLAY:-}${WAYLAND_DISPLAY:-}" ]] || { printf >&2 'Run this from a graphical desktop terminal.\n'; exit 2; }
        stage=$(realpath -e -- "$2")
        [[ -x "$stage/Haven" && -f "$stage/Haven.deps.json" ]] || { printf >&2 'Expected a verified opt-in Haven publish, not the installed application.\n'; exit 2; }
        [[ -d "$owner_home/.dotnet" ]] || { printf >&2 'The local .NET runtime at ~/.dotnet is unavailable.\n'; exit 2; }
        exec 9>"$base/session.lock"
        flock -n 9 || { printf >&2 'A pilot is already open for this profile.\n'; exit 2; }
        cd -- "$stage"
        # Keep normal input/display access but do not inherit provider keys or the regular Home profile.
        exec env -i PATH=/usr/bin:/bin LANG="${LANG:-C.UTF-8}"             HOME="$profile/home" XDG_CONFIG_HOME="$profile/config" XDG_DATA_HOME="$profile/data" XDG_CACHE_HOME="$profile/cache"             XDG_RUNTIME_DIR="${XDG_RUNTIME_DIR:-}" DISPLAY="${DISPLAY:-}" WAYLAND_DISPLAY="${WAYLAND_DISPLAY:-}"             XAUTHORITY="${XAUTHORITY:-$owner_home/.Xauthority}" DBUS_SESSION_BUS_ADDRESS="unix:path=$base/no-host-session-bus"             DOTNET_ROOT="$owner_home/.dotnet" HAVEN_OPERATION_LIVE_SOURCE="$project/$relative"             "$stage/Haven"
        ;;
    *)
        printf >&2 'Use paths, seed, or launch.\n'
        exit 2
        ;;
esac
