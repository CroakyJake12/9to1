# Build section ownership product declaration — verification

**Date:** 2026-12-20  
**Request:** R-0007 / C-0007 (V10-REQ-00508)

## Implemented

- Added `BuildSectionOwnershipService` in `Haven.Desktop/Services`: declares the Build section `s4.C.c` with existing owners:
  - product `product.build` → `F-PLAT`
  - experience `experience.build.start` → `F-IFACE`
  - capability `platform.app.activate` → `F-PLAT`
  - capability `deploy.apply` → `F-DEV`
  - authority `authority.build.policy` → `F-TRUST`
  - competing capability `platform.app.register` → `F-PLAT`
- On the first product V10 runtime boot (`V10FoundationService.GetRuntimeAsync`), the declaration registers the product/experience/authority owners and existing capability ownership descriptors in the canonical `SectionOwnership`/`RuntimeOwnershipRegistry`, then audits `s4.C.c` before the runtime is published to product services. An invalid declaration fails closed rather than silently publishing the runtime.
- `BuildSectionOwnershipService.InspectAsync` exposes the persisted canonical audit for product consumers.

## Verification

Launched the integrated `Haven.Desktop` Release build on private Xvfb `:98` with disposable profile `/tmp/opencode/haven-guardian-profile`, opened Settings → Permissions (triggering V10 runtime boot), and inspected the persisted canonical state:

- `platform.section-ownership.json` contains the registered owners and the `s4.C.c` audit:
  - **valid = true**
  - **issues = 0**
  - **registeredItems = 5**
  - message: **“Section 'Build' names only registered owners and introduces no unregistered competing capability or authority.”**
- Evidence: `platform.section-ownership.json`.
