#!/usr/bin/env bash
# Atomic stable build promotion and rollback for 9to1 on Linux.
#
# - Stages an immutable release directory under $HOME/.local/opt/9to1/releases/.
# - Never deletes historical builds (all remain available as rollback checkpoints).
# - Atomically swaps the `previous` and `current` symlinks via temp symlink + mv -Tf.
# - Keeps the permanent, version-independent launcher (~/.local/bin/9to1-launcher)
#   and application-menu entry (~/.local/share/applications/9to1.desktop) in sync.
set -euo pipefail
umask 077

script_dir="$(cd -- "$(dirname -- "$(realpath -e -- "$0")")" && pwd -P)"
default_repo="$(git -C "$script_dir" rev-parse --show-toplevel 2>/dev/null || dirname -- "$(dirname -- "$script_dir")")"

opt_root="${NINE_TO_ONE_OPT_ROOT:-$HOME/.local/opt/9to1}"
releases_root="$opt_root/releases"
bin_dir="${NINE_TO_ONE_BIN_DIR:-$HOME/.local/bin}"
desktop_dir="${NINE_TO_ONE_DESKTOP_DIR:-$HOME/.local/share/applications}"
repo="${NINE_TO_ONE_REPO:-$default_repo}"
icon_path="${NINE_TO_ONE_ICON:-$HOME/.local/share/icons/hicolor/192x192/apps/9to1.png}"
launcher_source="${NINE_TO_ONE_LAUNCHER_SOURCE:-$script_dir/9to1-launcher.sh}"
launcher_path="$bin_dir/9to1-launcher"
desktop_path="$desktop_dir/9to1.desktop"
lock_file="$opt_root/.promote.lock"

usage() {
    cat >&2 <<'USAGE'
Usage:
  promote-stable.sh promote PUBLISH_DIR FULL_COMMIT [--receipt GUARD_JSON] [--engines-from DIR] [--allow-non-main]
  promote-stable.sh rollback
  promote-stable.sh status
  promote-stable.sh install-launcher
USAGE
    exit 2
}

atomic_symlink() {
    local target="$1" link_path="$2" link_dir tmp_link
    link_dir="$(dirname -- "$link_path")"
    mkdir -p -- "$link_dir"
    tmp_link="$(mktemp -u "$link_dir/.link.XXXXXXXX")"
    ln -s -- "$target" "$tmp_link"
    mv -Tf -- "$tmp_link" "$link_path"
}

atomic_install_file() {
    local dest="$1" mode="$2" dest_dir tmp_file
    dest_dir="$(dirname -- "$dest")"
    mkdir -p -- "$dest_dir"
    tmp_file="$(mktemp "$dest_dir/.tmp.XXXXXXXX")"
    cat >"$tmp_file"
    chmod "$mode" "$tmp_file"
    mv -Tf -- "$tmp_file" "$dest"
}

install_launcher_and_desktop() {
    [[ -f "$launcher_source" ]] || {
        printf >&2 'Launcher template missing: %s\n' "$launcher_source"
        exit 1
    }
    atomic_install_file "$launcher_path" 0755 <"$launcher_source"

    local icon_line=""
    if [[ -f "$icon_path" ]]; then
        icon_line="Icon=$icon_path"
    else
        icon_line="Icon=applications-system"
    fi

    atomic_install_file "$desktop_path" 0644 <<DESKTOP
[Desktop Entry]
Version=1.0
Type=Application
Name=9to1
Comment=Open the 9to1 workspace (latest promoted stable build)
Exec="$launcher_path"
TryExec=$launcher_path
$icon_line
Terminal=false
Categories=Utility;
StartupNotify=true
StartupWMClass=Haven
DESKTOP

    if command -v desktop-file-validate >/dev/null 2>&1; then
        desktop-file-validate "$desktop_path" || {
            printf >&2 'Generated desktop entry failed validation: %s\n' "$desktop_path"
            exit 1
        }
    fi
    if command -v update-desktop-database >/dev/null 2>&1; then
        update-desktop-database "$desktop_dir" >/dev/null 2>&1 || true
    fi
}

cmd_status() {
    if [[ -x "$launcher_path" ]]; then
        NINE_TO_ONE_OPT_ROOT="$opt_root" NINE_TO_ONE_REPO="$repo" "$launcher_path" --status
    else
        printf 'launcher not installed at %s\n' "$launcher_path"
        for name in current previous; do
            if [[ -L "$opt_root/$name" ]]; then
                printf '%s: %s\n' "$name" "$(readlink -f -- "$opt_root/$name")"
            else
                printf '%s: none\n' "$name"
            fi
        done
    fi
    printf 'desktop:  %s\n' "$desktop_path"
    if [[ -f "$desktop_path" ]]; then
        grep -E '^(Exec|TryExec)=' "$desktop_path" | sed 's/^/  /'
    fi
}

cmd_rollback() {
    mkdir -p -- "$opt_root" "$releases_root"
    exec 9>"$lock_file"
    flock -x 9
    [[ -L "$opt_root/current" && -L "$opt_root/previous" ]] || {
        printf >&2 'Cannot rollback: both current and previous pointers must exist.\n'
        exit 1
    }
    local cur prev real_releases
    real_releases="$(realpath -e -- "$releases_root")"
    cur="$(realpath -e -- "$opt_root/current")"
    prev="$(realpath -e -- "$opt_root/previous")"
    [[ "$cur" == "$real_releases"/* && "$prev" == "$real_releases"/* ]] || {
        printf >&2 'Rollback pointers must resolve inside %s.\n' "$real_releases"
        exit 1
    }
    [[ -x "$prev/Haven" && -f "$prev/Haven.deps.json" ]] || {
        printf >&2 'Previous release is incomplete: %s\n' "$prev"
        exit 1
    }
    atomic_symlink "$cur" "$opt_root/previous"
    atomic_symlink "$prev" "$opt_root/current"
    printf 'Rolled back stable pointer:\n  current:  %s\n  previous: %s\n' "$prev" "$cur"
}

cmd_promote() {
    [[ $# -ge 2 ]] || usage
    local publish_dir rev receipt="" engines_from="" allow_non_main=0
    publish_dir="$(realpath -e -- "$1")"
    rev="$2"
    shift 2

    while [[ $# -gt 0 ]]; do
        case "$1" in
            --receipt)
                [[ $# -ge 2 ]] || usage
                receipt="$(realpath -e -- "$2")"
                shift 2
                ;;
            --engines-from)
                [[ $# -ge 2 ]] || usage
                engines_from="$(realpath -e -- "$2")"
                shift 2
                ;;
            --allow-non-main)
                allow_non_main=1
                shift
                ;;
            *)
                usage
                ;;
        esac
    done

    [[ "$rev" =~ ^[0-9a-f]{40}$ ]] || {
        printf >&2 'Expected a 40-character lowercase commit SHA, got: %s\n' "$rev"
        exit 2
    }
    git -C "$repo" cat-file -e "$rev^{commit}" 2>/dev/null || {
        printf >&2 'Commit not found in %s: %s\n' "$repo" "$rev"
        exit 2
    }
    if [[ "$allow_non_main" -eq 0 ]]; then
        git -C "$repo" merge-base --is-ancestor "$rev" main || {
            printf >&2 'Refusing to promote non-main commit %s (pass --allow-non-main to override).\n' "$rev"
            exit 2
        }
    fi

    [[ -d "$publish_dir" && -x "$publish_dir/Haven" && -f "$publish_dir/Haven.dll" && -f "$publish_dir/Haven.deps.json" ]] || {
        printf >&2 'Publish directory is missing required files (Haven, Haven.dll, Haven.deps.json): %s\n' "$publish_dir"
        exit 2
    }
    if command -v readelf >/dev/null 2>&1; then
        LC_ALL=C readelf -h "$publish_dir/Haven" | grep -q 'Machine:.*X86-64' || {
            printf >&2 'Expected Linux x86-64 Haven binary in %s\n' "$publish_dir"
            exit 2
        }
    fi

    if [[ -n "$receipt" ]]; then
        python3 - "$receipt" "$publish_dir" <<'PY'
import json, os, sys
receipt_path, publish_dir = sys.argv[1:]
with open(receipt_path, "r", encoding="utf-8") as handle:
    data = json.load(handle)
if data.get("result") != "OK" or data.get("exit_code") != 0:
    sys.exit(f"Build receipt is not OK: {receipt_path}")
cmd = data.get("command") or []
for flag in ("-o", "--output"):
    if flag in cmd:
        idx = cmd.index(flag) + 1
        if idx < len(cmd) and os.path.realpath(cmd[idx]) != os.path.realpath(publish_dir):
            sys.exit(f"Build receipt output does not match publish directory: {cmd[idx]} != {publish_dir}")
PY
    fi

    mkdir -p -- "$opt_root" "$releases_root"
    exec 9>"$lock_file"
    flock -x 9

    local short_rev="${rev:0:12}"
    local stage_tmp
    stage_tmp="$(mktemp -d "$releases_root/.staging-${short_rev}.XXXXXXXX")"
    cleanup_stage() {
        if [[ -n "${stage_tmp:-}" && -d "$stage_tmp" ]]; then
            chmod -R u+w -- "$stage_tmp" 2>/dev/null || true
            rm -rf -- "$stage_tmp"
        fi
    }
    trap cleanup_stage EXIT

    cp -a --reflink=auto -- "$publish_dir/." "$stage_tmp/"
    chmod -R u+w -- "$stage_tmp"

    if [[ -n "$engines_from" && ! -e "$stage_tmp/engines" ]]; then
        mkdir -p -- "$stage_tmp/engines"
        if [[ -d "$engines_from/chromium" ]]; then
            cp -a --reflink=auto -- "$engines_from/chromium" "$stage_tmp/engines/chromium"
            chmod -R u+w -- "$stage_tmp/engines/chromium"
        fi
        if [[ -d "$engines_from/firefox" ]]; then
            cp -a --reflink=auto -- "$engines_from/firefox" "$stage_tmp/engines/firefox"
            chmod -R u+w -- "$stage_tmp/engines/firefox"
        fi
    fi

    # Remove any stale stamp before verifying and stamping this exact commit.
    rm -f -- "$stage_tmp/preview-source-commit.txt"
    if [[ -x "$repo/eng/development/operation-live-pilot.sh" ]]; then
        bash "$repo/eng/development/operation-live-pilot.sh" verify-assets "$stage_tmp" "$rev"
    fi
    printf '%s\n' "$rev" >"$stage_tmp/preview-source-commit.txt"

    local release_name="$short_rev"
    if [[ -e "$releases_root/$release_name" || -L "$releases_root/$release_name" ]]; then
        release_name="${short_rev}-$(date -u +%Y%m%dT%H%M%SZ)"
    fi
    local release_dir="$releases_root/$release_name"
    local manifest_tmp="$releases_root/.${release_name}.sha256.tmp"
    local manifest_path="${release_dir}.sha256"

    (cd -- "$stage_tmp" && find . -type f -print0 | LC_ALL=C sort -z | xargs -0 -r sha256sum) >"$manifest_tmp"
    chmod 400 -- "$manifest_tmp"
    chmod -R a-w -- "$stage_tmp"

    mv -T --no-clobber -- "$stage_tmp" "$release_dir"
    if [[ -d "$stage_tmp" ]]; then
        printf >&2 'Release destination already exists: %s\n' "$release_dir"
        rm -f -- "$manifest_tmp"
        exit 1
    fi
    stage_tmp=""
    trap - EXIT
    mv -Tf -- "$manifest_tmp" "$manifest_path"

    (cd -- "$release_dir" && sha256sum --check --quiet --strict "$manifest_path")

    local old_current=""
    if [[ -L "$opt_root/current" ]]; then
        old_current="$(realpath -e -- "$opt_root/current" 2>/dev/null || true)"
    fi
    if [[ -n "$old_current" && "$old_current" != "$release_dir" ]]; then
        atomic_symlink "$old_current" "$opt_root/previous"
    fi
    atomic_symlink "$release_dir" "$opt_root/current"

    install_launcher_and_desktop

    printf 'Promoted stable 9to1 build:\n'
    printf '  commit:   %s\n' "$rev"
    printf '  current:  %s -> %s\n' "$opt_root/current" "$release_dir"
    if [[ -n "$old_current" && "$old_current" != "$release_dir" ]]; then
        printf '  previous: %s -> %s\n' "$opt_root/previous" "$old_current"
    fi
    printf '  launcher: %s\n' "$launcher_path"
    printf '  desktop:  %s\n' "$desktop_path"
}

[[ $# -ge 1 ]] || usage
action="$1"
shift
case "$action" in
    promote) cmd_promote "$@" ;;
    rollback) cmd_rollback "$@" ;;
    status) cmd_status "$@" ;;
    install-launcher) install_launcher_and_desktop ;;
    *) usage ;;
esac
