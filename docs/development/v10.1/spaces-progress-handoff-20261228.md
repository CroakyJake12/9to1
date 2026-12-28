# Spaces progress and options pass — 28 December 2026

## Scope and candidate

The isolated `dot/terra-spaces-20261228` branch starts from `73a3d9e53`.
`32d77e16c` changes observed progress presentation and message body font size;
`8c7b069aa` removes the unused permissions footer from the collapsed, unchanged conversation options panel. The footer remains present when the section is expanded or its draft action mode differs from the opening value. No permission check or grant changes.

Observed progress contains public stage IDs and elapsed durations only. Repeated stages are kept in order, capped to the latest 128 observations. It is not provider reasoning and does not satisfy a request for full thinking text. Expansion is per response and is not persisted.

## Evidence and status

- The exact `32d77e16c` candidate passed a guarded Linux Release build: exit 0, one warning, 168.5 seconds; 8 GiB available-memory floor, minimum observed 70.5 GiB. This is compilation, not functional or visual acceptance. Build log: `/tmp/terra-spaces-build-32d77e16c.log`.
- On a private Xvfb display and a fresh owner-only disposable profile, navigated the real built app through **Continue locally → Continue without downloading → Apps → Spaces**. Spaces opened normally; the intentionally isolated model socket caused the honest unavailable-model notice. No provider call was made and no user data was used. The screenshot captured at `/tmp/terra-spaces-candidate2.m7awK0/screen.png` is temporary and may be overwritten or removed.
- A separately built candidate at `7d1bb461c` opened Spaces through the same normal controls in its own owner-only disposable profile.
- Earlier launches of both candidates failed because this worker created the disposable application root with mode 755. The app correctly refused its credential store; close details identified owner-only permissions as the cause. Those failed attempts are invalid product evidence. New profiles used mode 700.
- Guarded Release build at `c38614daca2b99c5efd58d3564b5cdf4304dda4a` passed (exit 0, 166.0 seconds; minimum available 32,187 MiB with an 8,192 MiB floor). This is build evidence, not full acceptance. Log: `/tmp/terra-spaces-build-c38614dac.log`.
- At 1280×800, in the actual built app and mode-700 disposable profile, opened Options and saw no permissions footer while the section was collapsed and untouched. Expanded it; its warning and disabled Save appeared. Scrolled down and selected **Just chat** as a pending test choice, then collapsed Permissions: the warning and enabled Save remained. Pressed Cancel, reopened and expanded: **Basic actions** was again selected and Save was disabled. No permission save was attempted. Screenshots: `evidence/spaces-options-20261228/options-clean.png`, `options-expanded.png`, `options-dirty-collapsed.png`, and `options-cancelled.png`.
- A later 1024×768 inspection did not produce valid evidence: the isolated preview session ended with shell exit 143 and the captured conversion was corrupted. No smaller-window pass is claimed. No provider inference or live account was involved.
- The separately changed main revision `2bd6d0f4c` adjusts the response-presentation dropdown in the same CUI file; this isolated pass does not verify their integration.
- No real response was generated. The progress disclosure, stage display, font-size adjustment, indentation and regenerate-response crash are not functionally or visually accepted. The reported crash has not been reproduced or root-caused; recent default-profile logs contain no matching stack. No full-thinking or `Reading Response` status has been implemented.
- Conversation-details and other top panels require further owner-reference comparison and modernisation. No code-test suites were run; owner interaction-first acceptance remains authoritative.

No merge, deployment, push, GPU inference, model download or modification of the owner's live profile was performed.
