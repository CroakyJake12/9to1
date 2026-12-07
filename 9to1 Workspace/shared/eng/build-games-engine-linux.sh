#!/usr/bin/env bash
# Package the official .NET distribution of the exact pinned Games engine revision.
# A changed gitlink requires a reviewed, matching .NET distribution before publishing.
set -euo pipefail
root="$(git -C "$(dirname "${BASH_SOURCE[0]}")" rev-parse --show-toplevel)"
relative='9to1 Workspace/Games/Source/Godot'
out="${1:?Provide engine output directory}"
rid="${2:-linux-x64}"
release=4.7.2
revision=ed1daf0bf001b61586d9930840f2f1394092c079
case "$rid:$(uname -m)" in
 linux-x64:x86_64)
  arch=x86_64
  sha=129f82db7bafd54ae14bb5bb284041c73860e8c7a009a3a026ca5e946cbff247 ;;
 linux-arm64:aarch64)
  arch=arm64
  sha=0dc8ad63feacc6c19d7cb5c89ae828085b0ac3fa8039bc816a08a0537744e523 ;;
 *) echo 'Native architecture mismatch' >&2; exit 64 ;;
esac
pin="$(git -C "$root" ls-files -s -- "$relative" | awk '$1 == 160000 {print $2}')"
[[ "$pin" == "$revision" ]] || { echo 'Update the pinned .NET distribution for the new Games engine commit before packaging.' >&2; exit 65; }
archive="Godot_v${release}-stable_mono_linux_${arch}.zip"
mkdir -p -- "$(dirname -- "$out")"
tmp="$(mktemp -d "$(dirname -- "$out")/.godot-stage.XXXXXXXX")"
trap 'rm -rf -- "$tmp"' EXIT
if [[ -n "${GODOT_DIST_CACHE:-}" ]]; then
 cp -- "$GODOT_DIST_CACHE/$archive" "$tmp/$archive"
else
 curl --fail --location --silent --show-error --retry 1 --max-time 180 \
  --output "$tmp/$archive" \
  "https://github.com/godotengine/godot-builds/releases/download/$release-stable/$archive"
fi
(cd "$tmp"; printf '%s  %s\n' "$sha" "$archive" | sha256sum --check --status) || {
 echo 'Games engine archive checksum mismatch.' >&2; exit 65;
}
unzip -q "$tmp/$archive" -d "$tmp/unpacked"
engine="$tmp/unpacked/${archive%.zip}"
binary="$engine/Godot_v${release}-stable_mono_linux.${arch}"
[[ -f "$binary" && -d "$engine/GodotSharp" ]] || { echo 'Games engine archive is missing its .NET payload.' >&2; exit 66; }
mv -- "$binary" "$engine/godot"
chmod 0755 "$engine/godot"
version="$("$engine/godot" --headless --version)"
[[ "$version" == "$release.stable.mono.official.${revision:0:9}" ]] || {
 printf 'Unexpected Games .NET engine version: %s\n' "$version" >&2; exit 65;
}
printf '%s\n' "$pin" > "$engine/source-commit.txt"
printf '%s\n' "$version" > "$engine/version.txt"
printf '%s  %s\n' "$sha" "$archive" > "$engine/archive-sha256.txt"
if [[ -d "$out" && ! -L "$out" ]]; then
 rmdir -- "$out" || { echo 'Use an empty engine output directory.' >&2; exit 73; }
fi
if [[ -e "$out" || -L "$out" ]]; then echo 'Use an empty engine output directory.' >&2; exit 73; fi
mv -T -- "$engine" "$out"
