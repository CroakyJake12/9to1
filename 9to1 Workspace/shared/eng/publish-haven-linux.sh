#!/usr/bin/env bash
# FILE DOCUMENTATION
# Where: eng/publish-haven-linux.sh in the repository build/support layer.
# What: Publishes the existing Haven.Desktop net10.0 host for Ubuntu-compatible linux-x64 or linux-arm64 (cross-publish supported) and packages only the resulting publish artifacts, including the pinned .NET Games engine for the target RID and a package manifest.
# Why: Keeps Linux packaging explicit, reproducible, non-boot-critical, and separate from the existing Windows target.
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
project="$repo_root/src/Haven.Desktop/Haven.Desktop.csproj"
rid="${HAVEN_LINUX_RID:-$(uname -m)}"
if [[ "$rid" == "x86_64" ]]; then rid="linux-x64"; elif [[ "$rid" == "aarch64" ]]; then rid="linux-arm64"; fi
configuration="${HAVEN_CONFIGURATION:-Release}"
artifacts_root="${HAVEN_ARTIFACTS_DIR:-$repo_root/artifacts/linux/$rid}"
publish_dir="$artifacts_root/publish"
package_path="$artifacts_root/haven-linux-$rid.tar.gz"

if [[ "$rid" != "linux-x64" && "$rid" != "linux-arm64" ]]; then
  printf 'Unsupported Haven Linux RID: %s (supported: linux-x64, linux-arm64)\n' "$rid" >&2
  exit 64
fi

if [[ ! -f "$project" ]]; then
  printf 'Haven desktop project not found: %s\n' "$project" >&2
  exit 66
fi

# This directory contains generated build output only. Removing it prevents stale files
# from being mixed into a package that must contain actual output from this publish run.
if [[ -z "$artifacts_root" || "$artifacts_root" == "/" || "$artifacts_root" == "$repo_root" ]]; then
  printf 'Refusing to clear unsafe artifacts directory: %s\n' "$artifacts_root" >&2
  exit 64
fi
rm -rf "$artifacts_root"
mkdir -p "$publish_dir"

self_contained="${HAVEN_SELF_CONTAINED:-false}"
dotnet_bin="${HAVEN_DOTNET:-$HOME/.dotnet/dotnet}"
[[ -x "$dotnet_bin" ]] || dotnet_bin="$(command -v dotnet || true)"
if [[ -z "$dotnet_bin" || ! -x "$dotnet_bin" ]]; then
  printf 'No usable dotnet SDK found (set HAVEN_DOTNET).\n' >&2
  exit 66
fi

# Serialize every dotnet invocation through the shared SDK lock and the
# low-memory guard when this checkout provides them (the development-PC and
# ARM-laptop contract). Fall back to a direct call only outside such a
# checkout, and say so on stderr; never silently bypass the guard.
toplevel="$(git -C "$repo_root" rev-parse --show-toplevel 2>/dev/null || true)"
guard=""
if [[ -n "$toplevel" && -f "$toplevel/eng/development/guarded_lowmem_build.py" ]]; then
  guard="$toplevel/eng/development/guarded_lowmem_build.py"
fi
sdk_lock="${HAVEN_SDK_LOCK:-$HOME/.local/state/9to1-sdk.lock}"

publish_args=(
  publish "$project"
  --configuration "$configuration"
  --framework net10.0
  --runtime "$rid"
  --self-contained "$self_contained"
  -p:UseAppHost=true
  -m:1
  -p:UseSharedCompilation=false
  -p:EnableWindowsTargeting=true
  --output "$publish_dir"
)

if [[ -n "$guard" ]]; then
  mkdir -p "$(dirname "$sdk_lock")"
  flock --close -w 1200 "$sdk_lock" \
    python3 -B "$guard" --floor-mib 8192 --timeout 900 -- \
    "$dotnet_bin" "${publish_args[@]}"
else
  printf 'WARNING: guarded_lowmem_build.py not found; running dotnet publish directly.\n' >&2
  "$dotnet_bin" "${publish_args[@]}"
fi

required_artifacts=(
  "$publish_dir/Haven"
  "$publish_dir/Haven.dll"
  "$publish_dir/Haven.runtimeconfig.json"
)

for artifact in "${required_artifacts[@]}"; do
  if [[ ! -f "$artifact" ]]; then
    printf 'Required publish artifact missing: %s\n' "$artifact" >&2
    exit 65
  fi
done

if [[ ! -x "$publish_dir/Haven" ]]; then
  printf 'Published Linux apphost is not executable: %s\n' "$publish_dir/Haven" >&2
  exit 65
fi

bash "$repo_root/eng/build-canvas-engine-linux.sh" "$publish_dir" "$rid"

"$repo_root/eng/build-games-engine-linux.sh" "$publish_dir/engines/godot" "$rid"

# Package manifest: exact target identity proven from the produced binaries
# (ELF machine), never assumed from the staging host. The canvas/games engine
# scripts already fail staging on an architecture mismatch.
source_revision="$(git -C "$repo_root" rev-parse HEAD 2>/dev/null || printf 'unknown')"
elf_machine_of() {
  python3 -c 'import struct,sys; d=open(sys.argv[1],"rb").read(20); print(struct.unpack_from("<H", d, 18)[0] if d[:4]==b"\x7fELF" and len(d)==20 else "invalid")' "$1"
}
apphost_machine="$(elf_machine_of "$publish_dir/Haven")"
godot_machine="$(elf_machine_of "$publish_dir/engines/godot/godot")"
expected_machine=62; [[ "$rid" == "linux-arm64" ]] && expected_machine=183
if [[ "$apphost_machine" != "$expected_machine" || "$godot_machine" != "$expected_machine" ]]; then
  printf 'Package architecture mismatch for %s: apphost ELF %s, godot ELF %s, expected %s (no x64/arm64 substitution).\n' \
    "$rid" "$apphost_machine" "$godot_machine" "$expected_machine" >&2
  exit 65
fi
python3 - "$publish_dir/9to1-package-manifest.json" <<PYEOF
import json, sys, pathlib
publish = pathlib.Path("$publish_dir")
godot_dir = publish / "engines" / "godot"
def lines(p):
    try: return pathlib.Path(p).read_text().strip().splitlines()
    except OSError: return []
target = dict((l.split("=",1)+[""])[:2] for l in lines(godot_dir/"target.txt") if "=" in l)
archive_sha = (lines(godot_dir/"archive-sha256.txt") or [""])[0].split(" ")[0]
manifest = {
  "schema": 1,
  "package": "haven-linux-$rid.tar.gz",
  "runtime_identifier": "$rid",
  "target_framework": "net10.0",
  "self_contained": "$self_contained" == "true",
  "host_arch": "$(uname -m)",
  "source_revision": "$source_revision",
  "apphost": {"path": "Haven", "elf_machine": int("$apphost_machine")},
  "games_engine": {
    "path": "engines/godot/godot",
    "elf_machine": int("$godot_machine"),
    "version": (lines(godot_dir/"version.txt") or [""])[0],
    "source_commit": (lines(godot_dir/"source-commit.txt") or [""])[0],
    "archive_sha256": archive_sha,
    "executed_on_staging_host": target.get("executed_on_staging_host") == "true",
  },
}
pathlib.Path(sys.argv[1]).write_text(json.dumps(manifest, indent=2, sort_keys=True) + "\n")
PYEOF
cp "$publish_dir/9to1-package-manifest.json" "$artifacts_root/publish-manifest.json"

tar -C "$publish_dir" -czf "$package_path" .

if [[ ! -s "$package_path" ]]; then
  printf 'Linux package was not created: %s\n' "$package_path" >&2
  exit 65
fi

printf 'Publish directory: %s\n' "$publish_dir"
printf 'Linux package: %s\n' "$package_path"
