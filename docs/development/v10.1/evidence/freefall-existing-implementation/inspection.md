# Existing Freefall implementation — locate, inspect, verify, integrate

**Date:** 2026-12-20  
**Owner direction:** Freefall already has an existing implementation; locate/inspect/verify/integrate through canonical interfaces; do not rebuild or treat source revision as owner-blocked.

## Located existing implementation

- **Donor source tree:** pinned upstream Freefall (`https://github.com/walidboulanouar/freefall`, MIT, commit `a6bd2ef7f8ec3f9546e16b10a73d0e1864678286`, archive SHA-256 `02e27d7b3da6c99d9b58dac80ad32fbdb5548843294924dc59931b5646a5387e`, 485 files). Existing local-fork commit `6afbb8053` and Linux parity additions `fbf4e1c70` were inspected in repository history. The committed local fork is now materialised in the main tree at `9to1 OS/platform/Source/Freefall` with `9to1 OS/platform/Source/DONOR-PROVENANCE.md`; `eng/check-donor-sources.py --local-only` reports `LOCAL FORK: Blitz/freefall ... content digest verified over 485 files` while preserving the prior 6 unrelated baseline issues.
- **Existing Blitz/MIP runtime implementation:** inspected Job 11 commit `144de4a9b` (`Haven.Core/Blitz/BlitzContracts.cs`, `BlitzAuthority.cs`, `Haven.Core/Mip/MipContracts.cs`, `MipAuthority.cs`, `Haven.Application/Tools/ComputerToolRuntime.cs`, `Haven.Infrastructure/Platform/BlitzComputerToolTargetAdapter.cs`). It established the canonical design: Guardian capture/input lease basis epochs, exact-effect MIP typed dispatch/receipts/idempotency, Dulche thread/run binding, Shared Compute admission, GMP metadata summary and 9UI projection. That legacy stack is not duplicated; the V10.1 canonical owners are `NineToOne.V10` (`IBlitzSessionService`, `IToolRegistry`, `IComputeService`, `IThreadService`, Guardian permission authority).
- **Current canonical runtime:** `NineToOne.V10.Intelligence.BlitzSessionService` (`rt.Blitz`) plus `Mip` tool registry / operation runtime and Guardian permissions. It is the single integration target.

## Integration slice

- Added `IFreefallBlitzAdapter`/`FreefallBlitzAdapter` (`rt.FreefallBlitz`) in `NineToOne.V10.Intelligence`: donor identity/provenance record plus thin mapping of Freefall command grammar into typed canonical Blitz session actions (no donor UI/router/permission/memory/scheduler/storage adoption, no donor execution rebuild).
- Consequential donor commands (click, double, drag, type, press, open, hold, release) require exact review/approval; observations/scrolling/focus/move/wait/say/done/point/inspect map without review; partial/unterminated/unsupported commands fail closed.
- `BlitzSessionService.ActAsync` now enforces Guardian `blitz.action` deny-by-default permission at dispatch before operation execution, while keeping review-required and exact-approval paths.
- Runtime verification `intel.freefall-blitz-integration` passes in the 95/95 `v10 verify` suite; Desktop Release build remains 0 errors.

## Remaining qualification (honest limits)

- Donor Python/Swift/Rust code was inspected and source custody verified; it was not executed in this slice. Live macOS/Linux/Windows capture/input platform adapter qualification (BLITZ-03/ADD-047) and measured latency remain separate qualification work.
