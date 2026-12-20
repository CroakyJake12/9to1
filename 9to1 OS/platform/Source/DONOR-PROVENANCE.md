# Platform donor source provenance

This file is the app-local provenance record for donors materialised under
`9to1 OS/platform/Source/`. 9to1-added records live here, outside each donor
tree, so a donor tree stays byte-identical to its pinned upstream archive.

## Blitz / Freefall (Job 10-freefall, OWNER-10)

| Donor | Canonical repository | Pinned commit | Source | Licence retained |
| --- | --- | --- | --- | --- |
| freefall | https://github.com/walidboulanouar/freefall | a6bd2ef7f8ec3f9546e16b10a73d0e1864678286 | `Source/Freefall` | `LICENSE` |

- Repository (recorded twice for the checker, canonical and working URL are the same upstream): https://github.com/walidboulanouar/freefall
- Pinned commit: a6bd2ef7f8ec3f9546e16b10a73d0e1864678286
- Licence file: LICENSE — full MIT text, "Copyright (c) 2026 Freefall contributors". This is the sole licence file in the donor tree (no NOTICE/COPYING/AUTHORS files upstream). Author attribution in the tree: pyproject.toml `authors = [{ name = "Freefall contributors" }]`.
- Archive identity: `source.tar.gz` SHA-256 `02e27d7b3da6c99d9b58dac80ad32fbdb5548843294924dc59931b5646a5387e` (8,712,204 bytes, gzip integrity verified); archive top directory `freefall-a6bd2ef7f8ec3f9546e16b10a73d0e1864678286/` matches the pin. Local operations custody path at acquisition was `~/.local/state/9to1-operations/freefall-donor-a6bd2ef7f8ec3f9546e16b10a73d0e1864678286/` (outside the repository; not a source of truth for a fresh checkout — this committed tree is).
- Materialisation: one shared local copy, byte-identical extraction of the pinned archive (485 files). Content digest (the checker's `snapshot_digest` over relative paths and per-file SHA-256): `06da0fcc423b3f146b6a0fbea01e6a62b162f9a18b26343913d1b178f955ed6c`. No upstream file was edited, renamed, pruned or reformatted. One donor source file (`clients/windows/src/bin/fixture.rs`) matches the repository root `**/bin/` ignore pattern by directory name; it is committed force-added so the tree is complete — `bin/` there is a Rust source directory, not build output.
- Fork status: local in-tree fork only. No remote fork was created and nothing was published (queue rule: no remote fork/clone/push). The registry therefore records `"fork": null` for this donor; do not invent a controlled-fork URL for it.
- Integration boundary (BLITZ-01/02/03, PF-12): "Freefall" is the upstream donor name retained here and in `LICENSE`; "Blitz" is the 9to1 integration name (CAP-BLITZ). This record adopts nothing at runtime. The donor's independent UI (`app/Sources/FreefallApp`, client overlay/buddy UI), model router (`src/freefall/providers`, `live/`), permission/safety authority (`safety/`), memory/app-notes, server/tasks scheduler and storage, MCP server (`src/freefall/mcp`), and self-update mechanism (`update.py`, contacting github.com) are explicitly NOT adopted. Runtime integration belongs to the Blitz/MIP job through CAP-MIP/PL-ACT registration with Guardian capture/input leases, Dulche orchestration, Shared Compute admission, GMP-mediated disclosure and 9UI presentation.
- Dependencies recorded in-tree (nothing installed or built by this record): Python exact pins in `pyproject.toml` plus hashed `scripts/brain-lock.txt`; Rust exact `=` pins in `clients/*/Cargo.toml` plus `clients/Cargo.lock` (166 packages) and `clients/deny.toml`; Swift `app/Package.swift` with no external packages (Apple system frameworks only). Transitive dependency licence files are not vendored upstream and must be audited before any donor slice is built.
- Privacy recorded in-tree: the donor sends screen/voice/prompts to its configured model providers and writes local `runs/*.jsonl` logs containing prompts and typed text (its `SECURITY.md` states this); keys are read from the environment on the main path and from the macOS Keychain in the Swift client. None of those paths is adopted; canonical 9to1 credential, Guardian and GMP owners supersede them at integration time.
