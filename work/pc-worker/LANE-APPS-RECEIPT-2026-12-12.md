# LANE APPS receipt — 2026-12-12

Branch: private/beam-spaces-apps-20261212
Commit: 062cea82c
Scope: V8 s4.C.a.i.1 contextual native actions; app AI framework, floating AI bar continuity.

Implemented:
- FloatingAiBarState now tracks completed turns (TurnCount, IsMultiTurn).
- Single-turn quick prompts remain local; on the second completed turn PromotionRequested is raised once with the captured prompt/response/context/model/access mode.
- MarkPromoted() clears local quick-prompt state after the host saves the conversation to the canonical Space, preventing duplicated history/effects.
- Collapse() resets promotion tracking.
- Fixed stale SharedBar test expectation to match the Page root produced by CuiRichParser.

Tests (guarded broker, Release, net10.0):
- framework/CUI/AI.Tests/NineToOne.Cui.AI.Tests.csproj: 12 passed, 0 failed.
  - FloatingAiBarPromotionTests: 3 passed.
  - AppAiCoordinatorTests: 9 passed.

Integration seam for routing lane:
- Hosts (Spaces) should subscribe to FloatingAiBarState.PromotionRequested and persist the captured conversation via the canonical Chat/Tasks path, then call MarkPromoted().
- Live app/tab context resolution and typed action routing remain owned by AppAiCoordinator + IAppAiContext; this lane did not alter NewChatPage send path or TaskExecutionCoordinator.

Limitations:
- Promotion payload carries the latest turn only; full multi-turn history accumulation is deferred to the Spaces canonical conversation owner.
- No live Build project context adapter was added in this pass; AppAiCoordinator continues to rely on the host-supplied IAppAiContext.