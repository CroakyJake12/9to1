#!/usr/bin/env bash
set -euo pipefail
root="$(git -C "$(dirname "${BASH_SOURCE[0]}")" rev-parse --show-toplevel)"
relative='9to1 Workspace/Games/Source/Godot'
source_dir="$root/$relative"
out="${1:?Provide engine output directory}"
rid="${2:-linux-x64}"
case "$rid:$(uname -m)" in
 linux-x64:x86_64) arch=x86_64 ;;
 linux-arm64:aarch64) arch=arm64 ;;
 *) echo 'Native architecture mismatch' >&2; exit 64 ;;
esac
pin="$(git -C "$root" ls-files -s -- "$relative" | awk '$1 == 160000 {print $2}')"
[[ -f "$source_dir/SConstruct" && "$pin" =~ ^[0-9a-f]{40}$ ]] || { echo 'Initialize the pinned Games Godot submodule' >&2; exit 66; }
[[ "$(git -C "$source_dir" rev-parse HEAD)" == "$pin" ]] || exit 65
[[ -z "$(git -C "$source_dir" status --porcelain --untracked-files=no)" ]] || exit 65
scons_bin="${GODOT_SCONS:-scons}"
command -v "$scons_bin" >/dev/null
(cd "$source_dir"; "$scons_bin" platform=linuxbsd target=editor arch="$arch" accesskit=no -j"${GODOT_BUILD_JOBS:-4}")
binary="$source_dir/bin/godot.linuxbsd.editor.$arch"
[[ -x "$binary" ]]
version="$("$binary" --headless --version)"
mkdir -p "$out"
install -m 0755 "$binary" "$out/godot"
install -m 0644 "$source_dir/LICENSE.txt" "$source_dir/COPYRIGHT.txt" "$out/"
printf '%s\n' "$pin" > "$out/source-commit.txt"
printf '%s\n' "$version" > "$out/version.txt"
