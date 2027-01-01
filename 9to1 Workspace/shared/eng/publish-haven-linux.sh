#!/usr/bin/env bash
# FILE DOCUMENTATION
# Where: eng/publish-haven-linux.sh in the repository build/support layer.
# What: Publishes the existing Haven.Desktop host and records each staged engine.
# Games requires a separately provisioned, qualified UE6 checkout.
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

# A caller-supplied output path may point at a checkout, user data or an
# existing publish. Never delete its contents or mix different builds.
if [[ -L "$artifacts_root" || -e "$artifacts_root" && ! -d "$artifacts_root" ]]; then
  printf 'Choose a new, unlinked publish directory.\n' >&2
  exit 64
fi
python3 - "$artifacts_root" <<'PYOUTPUT'
from pathlib import Path
import sys
root = Path(sys.argv[1]).absolute()
if any(path.is_symlink() for path in (root, *root.parents)):
    raise SystemExit("Choose a publish directory without linked ancestors.")
root.mkdir(parents=True, exist_ok=True)
if any(root.iterdir()):
    raise SystemExit("Choose a fresh artifacts directory. Existing files have been preserved.")
PYOUTPUT
mkdir -- "$publish_dir"

self_contained="${HAVEN_SELF_CONTAINED:-false}"
if [[ "$self_contained" != "true" && "$self_contained" != "false" ]]; then
  printf 'HAVEN_SELF_CONTAINED must be true or false.\n' >&2
  exit 64
fi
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
  # Without --log the guard discards the SDK diagnostics. Keep the log
  # private, outside the publish tree and the distributable tarball.
  publish_log="$(mktemp "${TMPDIR:-/tmp}/haven-publish.XXXXXXXX")"
  printf 'Desktop publish log: %s\n' "$publish_log" >&2
  flock --close -w 1200 "$sdk_lock" \
    python3 -B "$guard" --floor-mib 8192 --timeout 900 --log "$publish_log" -- \
    "$dotnet_bin" "${publish_args[@]}" || {
      status=$?
      tail -n 40 "$publish_log" >&2
      exit "$status"
    }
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

# Chromium browser engine (linux-x64 only): stage the verified pinned runtime
# beside the application (engines/chromium/) reusing the reviewed pilot staging
# logic, which pins the exact manifest digest and refuses stamped/occupied
# destinations. The app re-verifies the full inventory on launch.
# Set HAVEN_CHROMIUM_RUNTIME_DIR to the retained runtime directory (containing
# runtime-manifest.json and chrome-linux64/). Set HAVEN_REQUIRE_CHROMIUM=1 for
# release packaging: a missing or invalid bundle then fails the package
# explicitly instead of silently shipping an app whose browser cannot start.
chromium_manifest_sha_value=""
chromium_machine=""
if [[ -n "${HAVEN_CHROMIUM_RUNTIME_DIR:-}" && "$rid" != "linux-x64" ]]; then
  printf 'HAVEN_CHROMIUM_RUNTIME_DIR is a linux-x64 runtime but the package RID is %s; refusing to stage a wrong-architecture browser.\n' "$rid" >&2
  exit 65
fi
if [[ "$rid" == "linux-x64" ]]; then
  if [[ -n "${HAVEN_CHROMIUM_RUNTIME_DIR:-}" ]]; then
    chromium_runtime_manifest="$HAVEN_CHROMIUM_RUNTIME_DIR/runtime-manifest.json"
    if [[ ! -f "$chromium_runtime_manifest" || -L "$chromium_runtime_manifest" ]]; then
      printf 'Pinned Chromium runtime manifest is missing: %s\n' "$chromium_runtime_manifest" >&2
      exit 65
    fi
    if [[ -z "$toplevel" || ! -f "$toplevel/eng/development/operation-live-pilot.sh" ]]; then
      printf 'Cannot locate the reviewed Chromium staging logic (eng/development/operation-live-pilot.sh).\n' >&2
      exit 65
    fi
    bash "$toplevel/eng/development/operation-live-pilot.sh" stage-chromium "$publish_dir" "$chromium_runtime_manifest"
    chromium_manifest_sha_value="$(sha256sum <"$publish_dir/engines/chromium/runtime-manifest.json" | cut -d' ' -f1)"
    if [[ "${HAVEN_REQUIRE_CHROMIUM:-}" == "1" && ! -f "$publish_dir/engines/chromium/chrome-linux64/chrome-sandbox" ]]; then
      # The retained Chrome-for-Testing archive has no sandbox helper; on hosts
      # restricting unprivileged user namespaces it aborts ("No usable
      # sandbox!"). A release bundle must ship the vendor helper (root-owned
      # 4755 via the root packager, as in the ARM pipeline) - never --no-sandbox.
      printf 'Staged Chromium bundle declares no chrome-sandbox helper; HAVEN_REQUIRE_CHROMIUM=1 refuses a bundle that cannot start sandboxed on user-namespace-restricted hosts.\n' >&2
      exit 65
    fi
  elif [[ "${HAVEN_REQUIRE_CHROMIUM:-}" == "1" ]]; then
    printf 'HAVEN_REQUIRE_CHROMIUM=1 but HAVEN_CHROMIUM_RUNTIME_DIR is unset; refusing to package without the verified Chromium browser bundle.\n' >&2
    exit 65
  fi
fi

# Package manifest: exact target identity proven from the produced binaries
# (ELF machine), never assumed from the staging host. Canvas checks its native ABI separately.
source_revision="$(git -C "$repo_root" rev-parse HEAD 2>/dev/null || printf 'unknown')"
elf_machine_of() {
  python3 -c 'import struct,sys; d=open(sys.argv[1],"rb").read(20); print(struct.unpack_from("<H", d, 18)[0] if d[:4]==b"\x7fELF" and len(d)==20 else "invalid")' "$1"
}
apphost_machine="$(elf_machine_of "$publish_dir/Haven")"
expected_machine=62; [[ "$rid" == "linux-arm64" ]] && expected_machine=183
if [[ "$apphost_machine" != "$expected_machine" ]]; then
  printf 'Package architecture mismatch for %s. Found apphost ELF %s, expected %s.\n' \
    "$rid" "$apphost_machine" "$expected_machine" >&2
  exit 65
fi
if [[ -n "$chromium_manifest_sha_value" ]]; then
  chromium_machine="$(elf_machine_of "$publish_dir/engines/chromium/chrome-linux64/chrome")"
  if [[ "$chromium_machine" != "62" ]]; then
    printf 'Staged Chromium binary ELF machine %s is not x86-64 (62); refusing the package.\n' "$chromium_machine" >&2
    exit 65
  fi
fi
python3 - "$publish_dir/9to1-package-manifest.json" "$rid" "$self_contained" "$source_revision" \
  "$apphost_machine" "$chromium_manifest_sha_value" "$chromium_machine" <<'PYEOF'
import json, platform, sys, pathlib
output, rid, self_contained, revision, apphost_machine, chromium_hash, chromium_machine = sys.argv[1:]
manifest = {
  "schema": 1,
  "package": f"haven-linux-{rid}.tar.gz",
  "runtime_identifier": rid,
  "target_framework": "net10.0",
  "self_contained": self_contained == "true",
  "host_arch": platform.machine(),
  "source_revision": revision,
  "apphost": {"path": "Haven", "elf_machine": int(apphost_machine)},
  "games_engine": None,
  "games": {"engine": "UE6", "provisioning": "external"},
  "browser_engine": (
    {
      "path": "engines/chromium/chrome-linux64/chrome",
      "manifest": "engines/chromium/runtime-manifest.json",
      "manifest_sha256": chromium_hash,
      "elf_machine": int(chromium_machine),
    }
    if chromium_hash else None
  ),
}
with pathlib.Path(output).open("x", encoding="utf-8") as stream:
    json.dump(manifest, stream, indent=2, sort_keys=True)
    stream.write("\n")
PYEOF
set -o noclobber
cat "$publish_dir/9to1-package-manifest.json" > "$artifacts_root/publish-manifest.json"
tar -C "$publish_dir" -czf - . > "$package_path"

if [[ ! -s "$package_path" ]]; then
  printf 'Linux package was not created: %s\n' "$package_path" >&2
  exit 65
fi

printf 'Publish directory: %s\n' "$publish_dir"
printf 'Linux package: %s\n' "$package_path"
