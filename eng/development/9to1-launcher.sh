#!/usr/bin/env bash
# Permanent, version-independent launcher for the promoted stable 9to1 build.
# Resolves the atomically updated ~/.local/opt/9to1/current symlink on every run.
# Named experimental review launchers (9to1-review-XX.sh) remain independent.
set -euo pipefail
umask 077

opt_root="${NINE_TO_ONE_OPT_ROOT:-$HOME/.local/opt/9to1}"
current_link="$opt_root/current"
previous_link="$opt_root/previous"
releases_root="$opt_root/releases"
repo="${NINE_TO_ONE_REPO:-/home/jacob/Documents/GitHub/9to1-worktrees/consolidated-review-20261224}"
profile_state="${NINE_TO_ONE_PROFILE_STATE:-$HOME/.local/state/9to1-latest-profile}"

mode="launch"
safe_mode_args=()
case "${1:-}" in
    --verify) mode="verify"; shift ;;
    --status) mode="status"; shift ;;
    --direct) mode="direct"; shift ;;
    --safe-mode) safe_mode_args=(--safe-mode); shift ;;
    --help|-h)
        printf 'Usage: %s [--safe-mode|--verify|--status|--direct [ARGS...]]\n' "$0"
        exit 0
        ;;
esac

resolve_release() {
    local link="$1" target real_releases
    [[ -L "$link" ]] || return 1
    real_releases="$(realpath -e -- "$releases_root")" || return 1
    target="$(realpath -e -- "$link")" || return 1
    [[ "$target" == "$real_releases"/* && -d "$target" && ! -L "$target" && -O "$target" ]] || return 1
    [[ -x "$target/Haven" && -f "$target/Haven.deps.json" ]] || return 1
    printf '%s\n' "$target"
}

release_commit() {
    local target="$1"
    if [[ -f "$target/preview-source-commit.txt" && ! -L "$target/preview-source-commit.txt" ]]; then
        cat "$target/preview-source-commit.txt"
    else
        printf 'unstamped (%s)\n' "$(basename -- "$target")"
    fi
}

verify_release() {
    local target="$1"
    local manifest="${target}.sha256"
    local revision
    if [[ -e "$manifest" || -L "$manifest" ]]; then
        [[ -f "$manifest" && ! -L "$manifest" && -O "$manifest" ]] || {
            printf >&2 'Invalid release manifest: %s\n' "$manifest"
            return 1
        }
        (cd "$target" && sha256sum --check --quiet --strict "$manifest") || {
            printf >&2 'Release checksum verification failed: %s\n' "$target"
            return 1
        }
    fi
    if [[ -e "$target/preview-source-commit.txt" || -L "$target/preview-source-commit.txt" ]]; then
        [[ -f "$target/preview-source-commit.txt" && ! -L "$target/preview-source-commit.txt" ]] || {
            printf >&2 'Invalid preview-source-commit.txt in %s\n' "$target"
            return 1
        }
        revision="$(cat "$target/preview-source-commit.txt")"
        [[ "$revision" =~ ^[[:xdigit:]]{40}$ ]] || {
            printf >&2 'Invalid commit stamp in %s: %s\n' "$target" "$revision"
            return 1
        }
        if [[ -x "$repo/eng/development/operation-live-pilot.sh" ]]; then
            bash "$repo/eng/development/operation-live-pilot.sh" verify-assets "$target" "$revision" >/dev/null || return 1
        fi
    fi
}

if [[ "$mode" == "status" ]]; then
    if cur="$(resolve_release "$current_link" 2>/dev/null)"; then
        printf 'current:  %s (%s)\n' "$cur" "$(release_commit "$cur")"
    else
        printf 'current:  unavailable\n'
    fi
    if prev="$(resolve_release "$previous_link" 2>/dev/null)"; then
        printf 'previous: %s (%s)\n' "$prev" "$(release_commit "$prev")"
    else
        printf 'previous: none\n'
    fi
    if [[ -d "$releases_root" ]]; then
        printf 'retained:\n'
        while IFS= read -r entry; do
            [[ -d "$entry" && ! -L "$entry" && "$(basename -- "$entry")" != .* ]] || continue
            printf '  - %s (%s)\n' "$(basename -- "$entry")" "$(release_commit "$entry")"
        done < <(find "$releases_root" -mindepth 1 -maxdepth 1 -type d | LC_ALL=C sort)
    fi
    exit 0
fi

release="$(resolve_release "$current_link")" || {
    printf >&2 'No valid stable 9to1 build is pointed to by %s.\n' "$current_link"
    exit 1
}

verify_release "$release" || exit 1

if [[ "$mode" == "verify" ]]; then
    printf '%s (%s)\n' "$release" "$(release_commit "$release")"
    exit 0
fi

if [[ -d "$HOME/.dotnet" ]]; then
    export DOTNET_ROOT="$HOME/.dotnet"
    export PATH="$DOTNET_ROOT:$PATH"
fi

if [[ "$mode" == "direct" ]]; then
    cd -- "$release"
    exec "$release/Haven" "${safe_mode_args[@]}" "$@"
fi

if [[ -x "$repo/eng/development/operation-live-pilot.sh" ]]; then
    export XDG_STATE_HOME="$profile_state"
    exec bash "$repo/eng/development/operation-live-pilot.sh" launch "$release" "${safe_mode_args[@]}"
fi

cd -- "$release"
exec "$release/Haven" "${safe_mode_args[@]}" "$@"
