# Haven Debian package

Build an unsigned local package on Linux from the finished [Haven publish](../9to1%20Workspace/shared/eng/publish-haven-linux.sh). Run from the repository root as a normal user. Packaging needs a Git checkout, Python 3.11+, dpkg 1.21.10+ with zstd and a fresh output path. The checks also need `cc`, `desktop-file-utils` and GNU coreutils.

The [existing amd64 packaging script](../9to1%20Workspace/shared/scripts/linux/package-haven.sh) takes a self-contained runtime. The recipe here takes the Linux publish with its source manifest, supports the framework-dependent desktop and includes checksums and icon metadata. Both produce a package named `haven`. They occupy the same install path.

## Build

Use the target architecture’s .NET 10 SDK and the producer’s pinned Canvas, Boards and Office inputs. Use an empty output directory. On x64, follow the [Canvas build notes](../9to1%20Workspace/Canvas/rnote-poc/PROVENANCE.md), [Boards worker guide](../9to1%20Workspace/Boards/Source/DONOR-PROVENANCE.md) [Office producer](../eng/development/build_office_linux_x64.py) and [Create media instructions](../9to1%20Workspace/Create/Media/README.md) first. Keep the locked Cargo inputs and native development libraries available for offline source staging. On arm64, build on the target architecture with its own Rust toolchain and dependencies. Keep Browse separate. The optional UE6 editor stays external. This recipe refuses an embedded browser or managed engine. It does not change any browser sandbox policy.

```bash
set -eu
work=$(mktemp -d)
export SOURCE_DATE_EPOCH=$(git log -1 --format=%ct)
export HAVEN_CANVAS_BUILD_ROOT="$work/canvas"
export HAVEN_DOTNET="${HAVEN_DOTNET:-$(command -v dotnet || printf '%s' "$HOME/.dotnet/dotnet")}"
if [ "$(uname -m)" = x86_64 ]; then
  python3 -B eng/development/build_canvas_linux_x64.py --verify
  python3 -B eng/development/build_boards_linux_x64.py --verify
  python3 -B eng/development/build_office_linux_x64.py --verify
fi
HAVEN_ARTIFACTS_DIR="$work/build" HAVEN_SELF_CONTAINED=false \
  bash "9to1 Workspace/shared/eng/publish-haven-linux.sh"
publish="$work/build/publish"
deb="$work/haven.deb"
python3 packaging/build-deb.py --publish-dir "$publish" --version 0.1.0~local1 --output "$deb"
```

Retain the full local Canvas receipt and corresponding source under `$HAVEN_CANVAS_BUILD_ROOT`. The package includes their hashes, the library identity and notices. Keep the source available for licence review. Local build paths stay in the private receipt.

On x64 the packager checks the staged Boards and Office workers, executable flags, files and notices against both producers and the inputs in this checkout. Keep the matching source revision available. The package declares dependencies for the native worker and document engine. Check that the target distribution provides `libmp3lame0` and `libvpx9` for the pinned Create binaries. Optional Office Java, GTK and Qt plug-ins may need separate desktop packages.

To reuse a trusted completed publish from this producer, set `publish` to its directory containing `9to1-package-manifest.json`. The package keeps the `haven` identity and installs the app under `/usr/lib/haven`. The desktop entry calls `/usr/bin/haven`. The manifest, ELF files and .NET metadata must agree on linux-x64 (amd64) or linux-arm64 (arm64). A framework-dependent publish requires the declared `dotnet-runtime-10.0` package on the target. With `HAVEN_SELF_CONTAINED=true` the publish must include the runtime.

## Verify without installing

```bash
python3 -B packaging/test_deb.py -v
sha256sum "$HAVEN_CANVAS_BUILD_ROOT"/{native-build.json,corresponding-source.tar.gz}
cat "$publish/docs/canvas-native/native-stage.json"
dpkg-deb --info "$deb"
dpkg-deb --contents "$deb"
dpkg-deb --raw-extract "$deb" "$work/unpacked"
test "$(ls -A "$work/unpacked/DEBIAN")" = control
desktop-file-validate "$work/unpacked/usr/share/applications/haven.desktop"
(cd "$work/unpacked" && sha256sum --strict --quiet -c usr/share/doc/haven/SHA256SUMS)
diff -qr "$publish" "$work/unpacked/usr/lib/haven"
python3 packaging/build-deb.py --publish-dir "$publish" --version 0.1.0~local1 --output "$work/repeat.deb"
cmp "$deb" "$work/repeat.deb"
sha256sum "$deb"
```

On a matching host with the required runtime, run `"$work/unpacked/usr/lib/haven/Haven" --9to1-update-probe` on the trusted build. Compare the printed revision and platform with the build record. The probe exits before opening the desktop.

Reproducibility covers identical publish bytes, executable flags, packaging inputs, version, tools and epoch. The epoch defaults to zero. Checksums detect changes but do not establish provenance. Before distribution, review the maintainer details, [component licences and corresponding source](../THIRD_PARTY.md), native dependencies and separate Browse package. Installation, launch, upgrade and removal with a disposable desktop profile still require verification.
