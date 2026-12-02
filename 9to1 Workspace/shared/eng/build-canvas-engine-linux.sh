#!/usr/bin/env bash
# Compile/stage the current Rnote bridge through the reviewed locked donor patch contract.
# The caller owns the shared SDK lock and guarded build process.
set -euo pipefail
script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repository_root="$(cd "$script_dir/../../.." && pwd)"
publish_dir="${1:?Usage: build-canvas-engine-linux.sh PUBLISH_DIRECTORY linux-x64|linux-arm64}"
rid="${2:?A native Linux RID is required}"
work="${HAVEN_CANVAS_BUILD_ROOT:-$repository_root/9to1 Workspace/shared/artifacts/canvas-native/$rid}"
arguments=(--root "$repository_root" --publish "$publish_dir" --rid "$rid" --work "$work" --jobs "${HAVEN_CANVAS_BUILD_JOBS:-1}")
if [[ -n "${HAVEN_CANVAS_TARGET_CACHE:-}" ]]; then
  arguments+=(--target-cache "$HAVEN_CANVAS_TARGET_CACHE")
fi
exec python3 -B "$script_dir/build-canvas-engine-linux.py" "${arguments[@]}"
