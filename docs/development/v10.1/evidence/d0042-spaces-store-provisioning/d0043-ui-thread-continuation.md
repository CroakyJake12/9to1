# D-0043 — Spaces startup UI-thread continuation after provisioning

**Date:** 2026-12-20  
**Owner:** platform-engineering  
**Branch:** `v10.1-shared-foundations`

## Root cause

The new-empty Spaces provisioning await added in `SpacesBrowseAppContentSession.InitializeDriverAsync` used `ConfigureAwait(false)`. That switched the continuation off the Avalonia UI dispatcher after the provisioning completed, so creating/activating the Spaces page (and restored-tab paths) ran on a worker thread and failed with `The calling thread cannot access this object because a different thread owns it.` The session then reported the original native app startup failure/owner retained.

## Fix

- Removed `ConfigureAwait(false)` from the provisioning await so `InitializeDriverAsync` keeps the UI dispatcher synchronization context established by `OnUiAsync` for the subsequent `SpacesHomePage` creation and `ActivateAsync`/restoration work.
- Provisioning itself remains in `SpacesLocalStoreEvidenceProvider`/`SpacesOriginalStoreSetupBackend`; identity and Home ownership binding now succeed before the registry seed while UI activation stays on the UI thread.

## Verification

- `Haven.Desktop` Release build: **0 errors**, 1 pre-existing `WebRtcVadSharp` warning.
- Spaces session retirement/unavailable tests: **3/3 passed**.
- `SpacesOriginalStoreSetupTests`: **13/13 passed** (fresh provisioning and existing-unbound preservation).
- `v10 verify`: **94/94 passed**.
- Real fresh-profile Spaces UI verification remains for Product Engineering Lead on the integrated main commit.
