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
