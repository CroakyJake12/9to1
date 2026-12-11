# Rolling updates (signed GitHub rolling lane)

One-click rolling updates for direct (non-Store, non-package-manager) installs,
implemented on the existing `IUpdateService` / `HavenDirectUpdateProvider` /
`UpdateOrchestrator` system — no parallel updater stack. The legacy placeholder
feed path is preserved and still used when the rolling lane is not configured.

## User flow

Settings → Updates:

1. **Check now** — asks the feed for a signed manifest for the selected channel
   and this process's actual platform (`linux-arm64`, `linux-x64`, `win-arm64`,
   `win-x64`, from OS + `RuntimeInformation.ProcessArchitecture`).
2. **Download update** — streams the signed asset into bounded staging with
   incremental SHA-256 + size gates, live percentage in the status line,
   **Cancel download** available; failures keep nothing and offer **Retry
   download**. No silent downgrade: equal/older version+build is "up to date",
   never an offer.
3. **Restart to apply update** — enabled only for a verified staged package.
   This writes the durable job, launches the separate `Haven.Updater`, and
   requests a clean shutdown. The updater waits for 9to1 to exit (refusing to
   touch a running install), re-verifies signature + SHA-256 + in-zip
   descriptor, extracts safely, atomically flips the version pointer, runs the
   new build's `--9to1-update-probe`, and **rolls back to the previous version
   on any probe/launch failure** (bad version quarantined as `<id>.failed`).

Channels: Stable / Preview / Development (legacy feeds) and **Rolling preview**
(explicit opt-in, wire name `rolling-preview`). Microsoft Store installs never
download here; the Store owns them.

## Install layout (portable direct installs only)

```
<install-root>/
  current.txt                 atomic pointer -> version id (authoritative)
  current -> versions/<id>    Unix symlink convenience (best-effort)
  versions/<version>-<build>/ extracted app (kept: current + previous)
  update-transaction.json     durable journal (prepared/switched/committed/rolledback)
  tools/Haven.Updater         separate updater shipped inside every rolling zip
  tools/update-signing-public.pem
```

First rolling install from a plain extracted portable zip is supported
(no pointer yet = bootstrap). Package-manager locations (`/usr/lib`,
`/usr/share`, snap/flatpak, `WindowsApps`, or a `.9to1-package-managed`
marker file) are **refused** — update those installs through their package
manager. No `sudo` is ever used or required. User data (projects, settings,
credentials under the app-data directory) is never read or written by the
installer; tests assert byte-identical preservation.

## Authenticity

- TLS to `api.github.com` only (HTTPS), repository `owner/repo` from
  `HAVEN_UPDATE_GITHUB_REPO`.
- Each manifest is verified against an RSA public key **pinned in product
  configuration** (`HAVEN_UPDATE_SIGNING_PUBLIC_KEY_PATH`, or bundled
  `tools/update-signing-public.pem`): RSA PKCS#1 v1.5 + SHA-256 over the
  canonical payload in `RollingReleaseManifestCodec` (mirrored byte-for-byte
  by `eng/release-delivery/rolling_release.py`).
- The signed payload pins version, build, revision, channel, platform,
  asset name (`9to1-{version}-{platform}.zip`), asset SHA-256 and size.
  The download must match all of them; the zip's own
  `9to1-update-package.json` descriptor must match too.
- Extraction rejects traversal, absolute/drive paths, backslashes, duplicate
  entries, symlinks and non-regular files, with entry/total size caps.
- GitHub token (private releases): read at request time from the credential
  store via `IProviderSecretStore` (`github-updates` / `rolling-token`),
  sent only as a Bearer header to the API. **Never** stored in source, the
  manifest, the job file, the package, logs, or process arguments. Without a
  token, private releases fail honestly (401/404 → Failed state).

## Release generation + publication (private only)

```
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out signing-private.pem   # once, custody offline
openssl rsa -in signing-private.pem -pubout -out update-signing-public.pem                # pin the PUBLIC key in builds
python3 eng/release-delivery/rolling_release.py package \
  --app-dir dist/linux-arm64 --out-dir out \
  --version 1.2.0 --build 20261211.3 --revision "$(git rev-parse HEAD)" \
  --channel rolling-preview --platform linux-arm64 --key signing-private.pem
python3 eng/release-delivery/rolling_release.py verify \
  --manifest out/rolling-manifest-rolling-preview-linux-arm64.json \
  --zip out/9to1-1.2.0-linux-arm64.zip --public-key update-signing-public.pem
```

The generator builds a reproducible zip (sorted entries, fixed 1980
timestamps, fixed modes, no comments/extra fields, symlinks refused) with the
descriptor injected. Repeat per platform; upload each zip + manifest as
assets of the `rolling-{channel}` **prerelease** in the **private** repo.

`eng/release-delivery/rolling-release.workflow.yml` is the manual-dispatch
publication workflow template: copy it into the private repo's
`.github/workflows/` only after the Owner approves the private destination.
It refuses to run unless the repository visibility is PRIVATE and needs the
`UPDATE_SIGNING_KEY_PEM` repository secret.

> **Hard rule:** do NOT publish to the public `CroakyJake12/9to1` repository
> (verified PUBLIC 2026-12-11), do not repurpose other releases, and do not
> create a repo or change visibility without explicit Owner approval of the
> private destination. Nothing was published by the implementing lane.

## Configuration (build/runtime)

| Variable | Meaning |
|---|---|
| `HAVEN_UPDATE_GITHUB_REPO` | `owner/repo` of the private rolling releases |
| `HAVEN_UPDATE_SIGNING_PUBLIC_KEY_PATH` | pinned public-key PEM path |
| `HAVEN_INSTALL_ROOT` | versioned install root override |
| credential store `github-updates`/`rolling-token` | private-release token |

Unconfigured = legacy behaviour (placeholder feeds report "not yet
configured" in Settings; Store installs unaffected). The lane 06 ARM64
package must bundle `tools/Haven.Updater` (published for the target RID) and
`tools/update-signing-public.pem` inside the zip, with the main executable
answering `--9to1-update-probe`.

## Limitations (honest)

- Windows: the authoritative pointer is `current.txt`; the `current` symlink
  is Unix-only. Relaunch uses the versioned executable directly.
- macOS has no rolling lane (unsupported platform id → honest refusal).
- The updater itself updates because each new zip carries a new
  `tools/Haven.Updater`; the running (old) updater applies it and exits.
- A user who vetoes app shutdown leaves the updater waiting; it times out and
  changes nothing (job remains/retry is possible after re-check).
- Probe proves identity + clean startup exit, not full GUI usability; that is
  verified by normal use/tests, honestly reported as such.
