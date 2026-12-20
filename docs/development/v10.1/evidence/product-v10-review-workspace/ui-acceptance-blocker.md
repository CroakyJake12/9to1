# R-0002 task-workspace UI acceptance — blocked checkpoint

**Date:** 2026-12-20  
**Candidate:** `product/v10.1-production` on platform `a5bba0e10` (R-0002 implementation `8d65255c8`)

Attempted real task-workspace UI acceptance in a fresh disposable profile:
- Fresh isolated `HOME=/tmp/opencode/haven-r0002-home`, `HAVEN_DATA_DIR=/tmp/opencode/haven-r0002-profile`, private Xvfb `:98` + Openbox.
- Completed onboarding **Continue locally**, opened Files once so the isolated `Documents/9to1` workspace was provisioned, and opened Spaces.
- Typing and sending a real message in Spaces failed before a task was created with repeated retained error:

`Home has not verified this profile's current Space store ownership.` at `OriginalSpaceRequestPolicySource.ReadAuthorityAsync` (`SPACE_POLICY_STORE_OWNERSHIP_UNAVAILABLE`).

- The fresh profile's `Home/state.json` contains `home.local-store-ownership` only for `ResourceKind: files`; no `spaces` ownership receipt was created.
- Settings → Security & Privacy → Permissions shows the **Spaces storage** card with **Inspect Spaces storage**, but clicking it did not visibly produce a snapshot/ownership options in the UI.
- Therefore no task with real history/assumptions could be created, so the canonical Action Log and Assumptions Bank panels cannot yet be interaction-verified.

Recorded in the shared coordination register as **D-0042** (high, owner platform-engineering) with this evidence. The R-0002 product adapter and CUI panels remain source/build verified; UI acceptance is blocked on provisioning/verifying the local `spaces` store ownership receipt in a fresh profile.
