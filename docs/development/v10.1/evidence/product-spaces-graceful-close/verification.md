# Graceful close verification (D-0061)

Date: 2026-12-24. Product branch `product/v10.1-production`.

## Scope and method

Disposable mode-700 profiles under `/tmp/opencode`, real desktop UI driven through a
nested X11 display (`Xephyr :98`, 1440x920). User close was delivered as the real
`WM_DELETE_WINDOW` client message to the Haven window, the equivalent native window-close
request without a window manager (the earlier `alt+F4` helper required a WM). Only local
fixtures under `/tmp/opencode` were used; no provider/model, GPU, network, credential or
host-OS changes were made.

## Landing pending-approval close with an open Files tab

- Profile: `/tmp/opencode/d0061j-profile`, home `/tmp/opencode/d0061j-home`.
- Fresh profile completed onboarding, opened Files (initial canonical workspace), then
  opened Build > Open project for `/tmp/opencode/d0061j-home/Documents/9to1/Projects/RestoreProbe`.
- Build's first-use path backfilled the canonical `stacks` app folder into the Files
  workspace record while the Files tab remained open.
- Screenshot `landing-files-pending-approval.png` shows the pending Build read approval
  with the Files tab open.
- Closing delivered `WM_DELETE_WINDOW`; the process exited within timeout and the captured
  log `landing-files-close-clean.log` contains no `[9to1 shutdown cause ...]` entries.

## Restored Build workbench pending-approval close

- Profile: `/tmp/opencode/d0061e-profile`, home `/tmp/opencode/d0061e-home` (manual
  project `RestoreProbe/NOTES.txt` previously opened and saved as a Build document tab).
- Relaunch restores the Build workbench during startup and reads the selected source
  through a pending Home approval.
- Screenshot `restored-build-approval.png` shows the pending restore read approval.
- Closing delivered `WM_DELETE_WINDOW`; the process exited cleanly and the captured log
  `restored-build-close-clean.log` contains no `[9to1 shutdown cause ...]` entries.

## Focused automated checks

- Release build of `Haven.Desktop.csproj`: 0 errors (guarded low-memory build).
- Regression set: `NativeAppContentRegistryTests`, `UnifiedWorkspaceHostLifetimeTests`,
  `BuildManualProjectAddressSessionTests`, `BuildBrowseAppContentAuthenticTests`,
  `BuildStartSessionPreferencesTests`: 53 passed, 0 failed.
- New owned-scope provenance guard test in
  `AppOriginalPreviewBootstrapBackgroundLifetimeTests`: 1 passed, 0 failed.

## Remaining limits

Native model replies and GPU-backed inference were not exercised (guest GPU remains
offline/absent as recorded under D-0062); this verification covers close/cancellation
custody only. No main merge or deployment performed.
