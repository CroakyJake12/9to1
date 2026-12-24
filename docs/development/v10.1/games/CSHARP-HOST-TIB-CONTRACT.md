# C# gameplay host contract — TIB-01..06 fail-closed classification

**Recorded:** 2026-12-23  
**Owner:** Principal Games & Unreal Engine Engineer (`games-unreal`)  
**Status:** engine-independent contract implemented and exercised with the production
`UnsupportedGameEngineTransactionalBridge`. **No UE6 C# runtime, Verse transaction bridge or
AutoRTFM qualification exists.**

The contract is `Haven.Application/Games/GamesCsharpHostContract.cs`. It is a classification and
fail-closed boundary for cross-language calls from C# gameplay; it is not a replacement C# runtime, not
a UE6 engine host and not a claim that Verse calls C# components. The production manifest
`GamesInteropManifest.Unqualified` is deliberately empty: nothing has been verified against the exact
pinned UE6 and Epic toolchain.

## TIB-01 — declared classification

`GamesInteropManifest` is versioned (schema 1), owned and lists each imported function/method/type with
owner, calling convention, `/GameTransactionOperationClass/` and allowed phases. A symbol absent from the
manifest throws `UnclassifiedSymbol`; a wrong manifest schema throws `ToolchainIncompatible` at load.
A declared but `Verified=false` symbol throws `ToolchainIncompatible`. Registration or discovery never
grants permission; Guardian/engine ownership still apply outside this contract.

## TIB-02 — attempt-local handles

`GamesCsharpAttempt.CreateHandle` creates a handle bound to the attempt. `RequireHandle` throws
`EscapedHandle` after abort/commit, for a handle from another attempt, or for a null handle.
`RequireDeclaredValue` rejects handles, deferred-effect records and attempts crossing the boundary.
Only declared value types may cross commit/abort; this build does not marshal arbitrary managed
references.

## TIB-03 — engine-mediated writes

A `ReversibleAttemptLocalOrEngineOwnedWrite` call fails closed with `UnqualifiedWrite` while the
registered bridge is `UnsupportedGameEngineTransactionalBridge` (its `SupportsCommitAbortReplay` and
`IsTransactionActive` are false). Ordinary P/Invoke, FFI, C ABI and the managed heap are not treated
as transaction-aware because they cross AutoRTFM-instrumented C++. A real qualified bridge would still
have to call `RequireOperationClass` and verify the exact engine object/revision.

## TIB-04 — post-commit effects

`DeferEffect(targetOwner, purpose, idempotencyKey)` records a pending effect with a stable
`OperationId`; it does not dispatch it. `Abort()` marks pending effects `Discarded`. In this build
`Commit()` cannot confirm the outermost commit because no qualified bridge exists; pending effects
become `Uncertain`, are not dispatched, and `Commit()` throws `DeferredEffectUncertain`.
`DispatchDeferred` refuses unless the outermost commit is confirmed through a qualified bridge.
No claim of atomic external delivery is made.

## TIB-05 — real qualification is required before advertising support

No real Verse-called C# operation has been run against UE6: commit, abort, retry, prohibited/deferred
effect leakage, exceptions, cancellation and nested/repeated attempts are all unverified. Therefore the
production bridge is `UnsupportedGameEngineTransactionalBridge`, `BridgeQualified` is false and no
transactional C# or Rust support is advertised. A fixture that reports qualified would not satisfy
TIB-05 and is not used as product evidence.

## TIB-06 — error codes

| Code | Meaning |
| --- | --- |
| `UnclassifiedSymbol` | Symbol not in the versioned interop manifest. |
| `IllegalPhase` | Call in a phase the declared entry does not allow, or on an ended attempt. |
| `EscapedHandle` | Attempt handle used after abort/commit or from another attempt. |
| `UnqualifiedWrite` | Engine-owned write attempted without a qualified bridge. |
| `DeferredEffectUncertain` | Non-rollbackable effect not deferred, or commit/dispatch not confirmed. |
| `ToolchainIncompatible` | Manifest schema or declared symbol not verified against the pinned toolchain. |

The manifest version and entries are intended to be carried in build/package provenance; incompatible
bridge versions fail at load rather than at a random call.

## Acceptance run — actual operation

```bash
export DOTNET_ROOT=$HOME/.dotnet10 PATH=$HOME/.dotnet10:$PATH
dotnet tools/games/canonical/bin/Release/net10.0/GamesCanonicalAcceptance.dll tib
```

Observed (`evidence/tib-01-06-fail-closed.txt`):

```text
refused code=ToolchainIncompatible :: wrong manifest version
bridgeQualified=false :: No qualified Verse transactional bridge is registered ...
allowed pure snapshot read inside attempt
refused code=UnclassifiedSymbol
refused code=IllegalPhase
refused code=ToolchainIncompatible :: declared but not verified
refused code=UnqualifiedWrite :: ordinary P/Invoke, FFI and C ABI are not transaction-aware
refused code=DeferredEffectUncertain :: must be captured with DeferEffect
refused code=EscapedHandle
aborted effect status=Discarded dispatched=false
refused code=DeferredEffectUncertain :: outermost commit cannot be confirmed
unconfirmed commit effect status=Uncertain dispatched=false
TIB_ACCEPTANCE=PASS codes=UnclassifiedSymbol,IllegalPhase,EscapedHandle,UnqualifiedWrite,DeferredEffectUncertain,ToolchainIncompatible
bridgeQualified=false dispatched=0 scope=contract-fail-closed-not-verse-runtime
```

This proves the contract's refusal paths and that the production bridge never advertises qualification.
It does **not** prove UE6/Verse C# execution, AutoRTFM, real commit/abort/replay, real deferred
delivery or Guardian permission integration. Those remain dependent on the UE6 editor build and a
qualified engine-side bridge.

## Not implemented

- Loading/compiling/executing a C# component in a UE6 gameplay runtime.
- A real Verse-called C# bridge, AutoRTFM qualification or engine-owned write.
- Post-commit dispatch through a real target owner with duplicate protection.
- Real retry reconciliation after an unknown acknowledgement.
- Wiring this contract into the Games editor as a Play/Test runtime. The canonical UI currently stages
  and edits canonical data only; it does not call this host contract or claim C# execution.

## Panel wiring (23 December, second pass)

The canonical panel now has a **Check TIB boundary** action wired to this contract (same unqualified
manifest and bridge). On the rebuilt product it showed:

```text
TIB boundary check: code=UnclassifiedSymbol; bridgeQualified=false; manifestEntries=0; deferred=discarded; dispatched=false.
```

It runs one unlisted C# engine-write call (refused), records a deferred `9to1 Wave` effect, calls
`Abort` (effect `Discarded`) and confirms nothing was dispatched. It does not run C# source, Verse or
auto-engine work. The ordinary panel actions (Add entity, Attach C# component, Stage again, property
editor, Close) are non-transactional canonical file operations, distinct from Verse gameplay
transactions and editor undo.

## 23 December (fourth pass) — ordinary C# host versus TIB

`GamesCsharpComponentHost` now really compiles and invokes ordinary C# component methods in a
collectible in-process context. It is engine-independent and **non-transactional**
(`GamesCsharpRunResult.Transactional=false`). It does not replace the TIB contract: a normal C# method
call is not treated as Verse transaction-aware, and engine-owned writes/deferred effects still fail
closed through the TIB host contract. Verified via CLI and the canonical panel's HUD button test event;
see `CUI-HUD-AND-CSHARP-HOST.md`. Persistent `GamesCsharpComponentSession` instances now reuse one
instance per target component across successive rendered HUD clicks within an open project (ClickCount 1
then 2), and multiple CUI buttons can dispatch to different C# components with separate sessions.
Declared `OnReady`/`OnExit` lifecycle methods are ordinary host calls (once at session start / release).
Public scalar component state can be saved under a profile-owned runtime state directory separate from
canonical/staging files and restored across relaunch (stale if script/canonical fingerprints changed).
This is still ordinary non-transactional C# state and does not change TIB-01..06. No real Verse
commit/abort/retry or AutoRTFM exists.
