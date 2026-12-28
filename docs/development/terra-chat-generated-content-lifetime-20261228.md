# P0 generated Chat content native parent ownership

Base d1914082765f9cd788624e203b752d5f1a1a7f51 (actual owner review source).
Actual reported crash: InvalidOperationException, HavenSceneControl already has
visual parent ContentPresenter of ChatTranscriptCuiView.GeneratedContentSlot,
at ContentPresenter.UpdateChild/Measure. No live profile read or Review14 restart.

## Source root cause and narrow correction

The shared ChatTranscript authored generated Object assigned a borrowed cached
per-message HavenSceneControl to ContentControl.Content directly during Text
binding evaluation. ContentPresenter visual-child changes are deferred until
layout. CUI keyed-repeat/conditional replacement can instantiate the successor
before old row removal; a prior presenter still parents the cached visual.
Additionally, ChatHavenScene.SetGeneratedContent created a new Container and
HavenSceneControl on every publication. Reused actual mount.Root already has a
HavenElement.Parent, and native child controls cannot belong to two renderers.

- ChatTranscriptCuiView: exact current generated message/attached slot
  presentation lease. Acquire only on actual attached authored Object,
  never speculative binding. Revoke prior exact lease before a new lease
  using a private Decorator's synchronous Child removal (both logical and
  visual), not a lazy ContentPresenter. Stale detaches cannot release newer
  lease; later reattachment only acquires current published ID. Reentrant
  UI reconciliation bounded. Refuse actual foreign uncontrolled parent.
- Slot itself is a plain opaque Control with a private actual Decorator
  presenter: CUI loader EnumerateControls recursively walks both ContentControl
  and Decorator children during row detach, invoking detach/dispose of authored
  CuiContainerControl descendants. Borrowed generated native control must stay
  under its actual domain mount and not be retired as a CUI authored child.
- ChatHavenScene.GeneratedContent: one retained actual HavenSceneControl and
  semantic root Container per exact message. Unchanged element reference
  sequence is a no-op. Different children are reconciled inside UpdateScene's
  existing coalesced native owner; retained native children, state, renderer,
  actions and subscriptions are not duplicated. Reject foreign parent or duplicate
  root before mutation. Removing current message releases ONLY its visual
  projection root/subscriptions and semantic parent. Actual
  ChatGenUiSurfaceMount original stop/drain, instance/registry and action
  permission owners remain unchanged; no child close is inferred from visual
  detach. Final native close still joins original CUI and domain owner.
- No ChatTranscript.cui, ChatTranscriptBindings, modal, selection/copy,
  progress or provider changes.

## Verification (pending)

Source-only initially, guarded serial SDK after existing Helium release.
Actual native private generated historical fixture explicitly synthetic; use
trusted custom HavenCanvas/board primitive, no provider or external/tool grant,
and real user local interactions. Capture original mounted board controls,
retained state/action across repeated unchanged/changed message projection,
CUI conditional/remount and branch return, then normal close and independent
cold reopen. Explicitly distinguish any component-only renderer reproduction
from whole app route and board instance state persistence. Exact evidence and
failure boundaries to be appended; no main/push/deploy, real user profile or
live :0.

## Actual verification completed (2026-12-28)

Exact 8c52dcd6041ac420584790b19f0bbb75d05d3bb1 built desktop Release under
serial guard exit0 (recovered incremental after executor interruption, 15.4s,
min available17673MiB floor8192); both fixture compilers exit0. First interrupted
log/no receipt preserved. Actual production-themed full-app native route PASS
representative P0 regression:

- Actual repository seeded one authored historical generated board+calculator
  record into the previously closed synthetic profile; 55 source-file hashes
  checked, Main/shared ancestor reference identical board message ID.
- Real native mouse stroke, five compact/wide layout-triggered transcript
  reprojection cycles, native tab hide/return: same visible stroke, no crash.
  Real Team branch selector selected shared-ancestor branch; existing ordinary
  returned with live original stroke, normally closed its original tab, then
  ordinary canonical URI mounted shared branch's new legitimate board owner.
- First whole normal close exit0; independent cold reopen exact selected
  shared branch + same historical board. Larger private viewport exposed entire
  actual toolbar; real draw, Undo and Redo observed same-region dark pixels
  0 -> 838 -> 0 -> 838. Final normal app close exit0. All private displays stopped.
  Historical 4 messages, 3 branches, exact board membership, original turns and
  4 attachments/original/derived hashes unchanged at every store check.
- Existing new-domain-owner/cold board instance stroke persistence remains
  open (blank on new owner); retained live tab/layout stroke preserved.
  Standard-height wheel/PageDown did not reach lower board tools, separate
  viewport defect. Component-only exact conditional remount harness failed
  missing HavenDangerBrush in its separate primitive theme startup, not admitted;
  no fake theme, no extra SDK. Actual full app is real rendered interaction,
  not direct simulated streaming/provider. Live provider stream race and full
  product visual parity remain unverified.

Durable local exact evidence:
`~/.local/state/9to1-operations/terra-generated-content-lifetime-20261228-evidence/8c52dcd60/`
AUDIT.md, SHA256SUMS, actual binary hashes, guards, historical seed, native
screenshots/checkpoints and action pixel receipt, failed harness evidence.
No real user profile, Review14 restart, actual provider, main merge/push/deploy.
