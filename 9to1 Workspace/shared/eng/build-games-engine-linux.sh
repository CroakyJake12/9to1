#!/usr/bin/env bash
# Package the official .NET distribution of the exact pinned Games engine revision.
# A changed gitlink requires a reviewed, matching .NET distribution before publishing.
# Cross-staging is supported: an x86_64 host may stage the pinned linux-arm64
# distribution (and vice versa) without executing it. The staged binary is then
# verified by archive SHA-256 and ELF machine type only, and target.txt records
# that it was not executed on the staging host. Native staging keeps the
# executable --version check below.
set -euo pipefail
root="$(git -C "$(dirname "${BASH_SOURCE[0]}")" rev-parse --show-toplevel)"
relative='9to1 Workspace/Games/Source/Godot'
out="${1:?Provide engine output directory}"
rid="${2:-linux-x64}"
release=4.7.2
revision=ed1daf0bf001b61586d9930840f2f1394092c079
host_arch="$(uname -m)"
case "$rid" in
 linux-x64)
  arch=x86_64
  elf_machine=62
  native_arch=x86_64
  sha=129f82db7bafd54ae14bb5bb284041c73860e8c7a009a3a026ca5e946cbff247 ;;
 linux-arm64)
  arch=arm64
  elf_machine=183
  native_arch=aarch64
  sha=0dc8ad63feacc6c19d7cb5c89ae828085b0ac3fa8039bc816a08a0537744e523 ;;
 *) echo "Unsupported Games engine RID: $rid (supported: linux-x64, linux-arm64)" >&2; exit 64 ;;
esac
cross_staged=false
[[ "$host_arch" == "$native_arch" ]] || cross_staged=true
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
# ELF54 e_machine (bytes 18-19, little-endian) proves the staged binary's
# architecture without executing it. No x64/arm64 substitution is possible:
# a mismatch fails staging instead of shipping the wrong engine.
actual_machine="$(python3 -c 'import struct,sys; d=open(sys.argv[1],"rb").read(20); print(struct.unpack_from("<H", d, 18)[0] if d[:4]==b"\x7fELF" and len(d)==20 else "invalid")' "$engine/godot")"
[[ "$actual_machine" == "$elf_machine" ]] || {
 echo "Staged Games engine ELF machine $actual_machine does not match $rid (expected $elf_machine)." >&2; exit 66;
}
[[ -f "$engine/GodotSharp/Api/Debug/GodotSharp.dll" || -f "$engine/GodotSharp/Api/Release/GodotSharp.dll" ]] || {
 echo 'Games engine archive is missing its managed GodotSharp payload.' >&2; exit 66;
}
if [[ "$cross_staged" == false ]]; then
 version="$("$engine/godot" --headless --version)"
 [[ "$version" == "$release.stable.mono.official.${revision:0:9}" ]] || {
  printf 'Unexpected Games .NET engine version: %s\n' "$version" >&2; exit 65;
 }
else
 # The pinned gitlink + archive SHA-256 identify the exact distribution; the
 # version string is the pinned release/revision format, NOT an executed
 # result. target.txt records executed_on_staging_host=false so consumers
 # must not treat cross-staged as native-verified.
 version="$release.stable.mono.official.${revision:0:9}"
 echo "Cross-staging $rid on $host_arch: engine not executed on this host." >&2
fi
printf '%s\n' "$pin" > "$engine/source-commit.txt"
printf '%s\n' "$version" > "$engine/version.txt"
printf '%s  %s\n' "$sha" "$archive" > "$engine/archive-sha256.txt"
printf 'rid=%s\nelf_machine=%s\nhost_arch=%s\nexecuted_on_staging_host=%s\n' \
 "$rid" "$actual_machine" "$host_arch" "$([[ "$cross_staged" == false ]] && echo true || echo false)" \
 > "$engine/target.txt"
if [[ -d "$out" && ! -L "$out" ]]; then
 rmdir -- "$out" || { echo 'Use an empty engine output directory.' >&2; exit 73; }
fi
if [[ -e "$out" || -L "$out" ]]; then echo 'Use an empty engine output directory.' >&2; exit 73; fi
mv -T -- "$engine" "$out"
