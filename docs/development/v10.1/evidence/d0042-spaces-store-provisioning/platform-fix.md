# D-0042 — fresh profile Spaces store ownership provisioning

**Date:** 2026-12-20  
**Owner:** platform-engineering  
**Branch:** `v10.1-shared-foundations`

## Root cause

A fresh profile had no durable Spaces settings store or `home.local-store-ownership` receipt for `spaces`. Opening Spaces seeded the built-in Space registry into a new settings store, but did not bind that newly created empty store through Home ownership. `OriginalSpaceRequestPolicySource.ReadAuthorityAsync` correctly refused dispatch because the store ownership receipt was absent (`SPACE_POLICY_STORE_OWNERSHIP_UNAVAILABLE`). Existing non-empty or unknown stores must not be adopted implicitly; they require explicit ownership review/import.

## Fix

- `SpacesLocalStoreEvidenceProvider` now exposes explicit new-empty provisioning (`CreateNewEmptyIdentityAsync` / `InspectExistingMetadataAsync` / `CompleteNewEmptyBinding`). Strict read-only inspection still never creates identity or ownership; only the exact newly created empty store receives a temporary new-empty lifecycle marker, cleared after Home acknowledges ownership.
- `SpacesOriginalStoreSetupBackend` handles `ProvisionNewEmpty`: if no existing settings metadata exists it creates the new-empty Spaces identity and binds it with `HomeLocalStoreOwnership.BindNewEmptyAsync`; existing stores (owned or unbound) are left unchanged and never adopted implicitly.
- `SpacesBrowseAppContentSession.InitializeDriverAsync` ensures the original new-empty Spaces store ownership before loading the Space registry, so a fresh profile can create/send Spaces tasks. Existing unbound stores still expose the explicit Settings review/import flow.

## Verification

- Added `SpacesOriginalStoreSetupTests.Fresh_profile_provisions_new_empty_spaces_ownership_and_existing_store_is_not_adopted`: fresh provisioning creates identity + verified Home binding, binding remains current after built-in registry seed, re-running is a no-op preserving identity, and an existing unbound seeded store remains unowned with `CanRequestImport` true.
- All `SpacesOriginalStoreSetupTests`: **13/13 passed**.
- `Haven.Desktop` Release build: **0 errors**, 1 pre-existing `WebRtcVadSharp` warning.
- `v10 verify`: **93/93 passed** (runtime evidence unchanged).
- Real fresh-profile Spaces UI acceptance remains for Product Engineering Lead to re-run against the integrated main commit.
