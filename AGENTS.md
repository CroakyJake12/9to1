# Working on 9to1

Use the owner’s current instructions and the **22 November 2026** product specification and Interface Atlas v4. The bundled four-volume specification governs behaviour. The approved Atlas decisions govern design. An owner-supplied replacement becomes current when it is received and identified. P1–P7 are proposals. [Current source register](docs/specification/owner-references/2026-11-22-atlas-v4/README.md)

## Overnight cloud continuation · 22 November 2026

The owner authorised overnight Haven shell and frontend work in the saved **9to1** cloud environment. Use its checked-out repository and authorised branch, following the [cloud handoff](docs/development/CLOUD-HANDOFF-2026-11-22.md). The PC checkout path, live user profile and GPU service procedures below apply to the development PC. In cloud, use the available build and rendering tools, preserve original evidence, and verify pushed branch revisions. Stop testing below 15% actual remaining Codex allowance. At 5% remaining, commit and push outstanding owned work, verify the remote revision, record the handoff, and stop before lock-out.

## Source and ownership

- Work on `main` in `/home/jacob/Documents/GitHub/9to1` on the development PC. Check the revision, existing changes and current file owners before editing. Keep one owner for the shared shell and theme system at any time.
- Preserve user edits, documents, sessions, profiles, source history and earlier evidence. Stage only owned paths. Keep donor code, required notices and canonical app identities intact.
- Author product presentation in CUI. Reuse the real service, route and state owner for both embedded and standalone apps. Keep platform code and approved donor capabilities behind their established interfaces.
- Pin the user flow and its relevant requirement before changing behaviour. Record the capability and evidence in the maintained feature inventory. Preserve compatible capabilities even when a prototype omits them. [Feature inventory](docs/development/refactor-2026-11-18/feature-inventory.md)

## GPU compatibility architecture · 28 November 2026

The owner's V6 requirements s2.B.c.iv.7–11 intentionally retain **Modern
Generation** and **Tesla V100** connection modes, multi-device selection, and
Volta Forever inside the isolated V100 VM. Read the
[source-adjacent requirements](eng/dulche/vendor/volta-forever/SPEC.md) before
changing this architecture. The maintained fork, immutable source/release pins,
licences and upgrade instructions live beside that file. Preserve stable
physical identities and existing runtime/thermal ownership. Source presence,
device selection and a passing CUDA kernel are not full-model or mixed-GPU
qualification; use the exact model/runtime evidence gates. The
[implementation record](docs/development/gpu-connections-20261128.md) separates
completed behavior from remaining native transport and qualification work.

## Build and inspect

Use the local guarded development workflow. The retired Sandbox plugin and its former skill are unnecessary. The shared SDK lock, guarded memory floor, disk budget, immutable runtime approval and managed profile still apply. Preserve resident workloads. Do not start or reconfigure an inference service as a side effect of development.

1. Build or run an owning test after each coherent edit. On the PC, acquire the existing serial SDK lock and use `eng/development/guarded_lowmem_build.py`. Retain the command, exit status and guard receipt.
2. Use the normal live-preview procedure to prepare and reload a verified candidate. Preserve the original profile and respect the app’s close decision. A failed exit requires the documented review and recovery path.
3. Inspect the actual window against the relevant Atlas route. Verify keyboard and pointer interaction, saved state, overflow, high contrast and representative accents where applicable. Check every changed line and section before integration.
4. Record the exact revision and distinguish test results, native observations, owner reports and pending checks. Keep failed evidence. A development checkpoint leaves outstanding release and independent acceptance gates open.

[Build and integration](docs/development/workflow.md) · [Native preview and recovery](docs/development/live-preview.md) · [Prior review and adopted countermeasures](docs/development/model-performance-feedback-2026-10-29.md)

## Coordination

For the 22 November pass, Astra personally owns implementation during the first hour. At the next safe boundary after that hour, checkpoint and hand coordination to the designated owner. During Astra’s Thunder assignment, Flash coordinates the UI and documentation workers and holds the shared CUI files. Record the actual receiving session and revision at each transfer. Assign each implementer exclusive files, an Atlas route, requirement IDs, observable acceptance conditions and a focused check. Review a small batch before admitting the next overlapping change.

Use local model workers only after the separate runtime owner supplies a tested handoff. Follow its actual identity, health, context and concurrency limits. Preserve each ticket’s message history and verify its output independently. Credentials stay in their designated store. Earlier team schedules, model entitlements, mail cadences and delivery instructions require current owner direction before activation.

Keep an action log, ownership record, blockers, working revision and test evidence through each handoff. For the 22 November pass, stop testing if the observed Codex allowance falls below 15%. The standing development thresholds also apply. At an observed 10% remaining development allowance, checkpoint and refresh the testing copy through its managed lifecycle. At an observed 5%, stop development and retain the handoff. Token estimates and elapsed time cannot establish either threshold. Historical dates in archived instructions are evidence of those sessions. The prior full instruction file can be inspected with `git show 8da96dbb3:AGENTS.md`.
