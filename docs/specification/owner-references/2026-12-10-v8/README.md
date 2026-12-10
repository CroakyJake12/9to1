# Current Agent authority: Specification V8 and Atlas V8

Owner order 10 December 2026 (superseding): Specification V8 is canonical and
`9to1-Atlas-V8.html` is the single active visual authority. This register
supersedes the 8 December source register's V7-draft / Atlas V7.7.2 selection
for the scopes V8 covers. Earlier registers remain byte-for-byte provenance.

## Source identities (verified 2026-12-10 against SHA256SUMS)

| Artifact | SHA-256 | Size | Repository location |
|---|---|---|---|
| 9to1-Specification-V8.md | `3f56f8c5def2de7f79b57a6630539e4489511d3a8bc896c3cfc60664045da6d3` | 1,370,126 | `9to1-Specification-V8.md` (this directory) |
| 9to1-Atlas-V8.html | `0c604f26a803b185d0909645e619bbea3be14270c3b74408752d3fdabd37bf89` | 32,119,453 | Durable pinned location `/home/jacob/Documents/9to1-v8-authority/9to1-Atlas-V8.html`; not committed (31 MB, following the V6 register precedent). Verify with `SHA256SUMS` before use. |
| references/9to1_Atlas_V7_7_2.html | `8c57d0ab952fc7bdf8f964444ba5834fcdb2df2155ee1434216ebd529f32a53b` | — | Provenance only, in authority package |
| references/9to1-build-concept-v3.html | `2cb2619235a4a93adad32edf633c1828d98ec765d6b6501be7ab3a05bd2985d8` | — | `references/` (Build V3 provenance) |
| references/9to1-build-workspace-v4.html | `1d4a1d5246c8527553c76a686a0b5f8e8c2c5d97491c7f20a360add99be5b64e` | — | `references/` (approved Build V4 visual reference) |
| references/9to1-games-immersive-v3.1.html | `8eb5cc6478fb06e9bf731114bad5200b5a6057b74fccfb3b37d075feeaa8032e` | — | `references/` (Games V3.1 provenance) |
| EMBER-NEXT-GOAL.md | `a4e45a989d648acb009dd15196109054a9145316496904c9a752a2379989ba39` | — | Authority package (consolidation order) |

Native owner documents: V8 editable copy
https://docs.google.com/document/d/1dvNRKZzA-xan6w1acTUTZk7yCGE0a5VP77wewkLPVBw ;
V7 source https://docs.google.com/document/d/1fM6ypn0DA5JXysoJnc2KzdtRNQIQL97fkFTEDGNMUZY ;
source Atlas https://drive.google.com/file/d/1a3d3I0hM9xKHL-YX8SqP6O_JifehtPIG/view .

## Scope and precedence (from Specification V8, lines 4–12)

- V8 = all 13 original V7 chapters + V7 repository amendments + integrated
  Develop supplements (Games V3.1-ACE, Build V3 correction as amended by
  Build V4 approval, proposed Games engine catalogue). Every inherited
  approved requirement remains in force unless a newer explicit Owner
  decision or V8 supplement expressly replaces it.
- Games: V3.1-ACE supersedes conflicting earlier scene-editor UI clauses.
  Resolutions D01–D13 remain proposals, not approved requirements.
- Build: V4 Workspace Editor (10 Dec approval) replaces conflicting fixed
  Code/Visual/Test layout requirements on the build-code and
  build-workspace-editor routes. Editor-only snapped corner resizing,
  seamless normal surfaces, independent per-tile scrolling, title-on-title
  tab grouping/ungrouping, explicit Edit layout control, document tools on
  the Build toolbar. Other Build routes unchanged.
- Do not use any older Atlas/Specification as standalone active authority.
  Historical text/Git history retained for provenance only.
- Each agent must identify V8, the applicable visual reference hash,
  requirements and verification evidence.

## Machine selector

`docs/specification/atlas-authority.json` scope `9to1-interface`:
`current_record = atlas-2026-12-10-v8`, superseding
`atlas-2026-12-06-v7-7-2` (retained as history).

## Evidence boundary

Atlas prototype behaviour in the HTML is a visual/interaction reference, not
proof of native implementation. Native claims require actual application
evidence per AGENTS.md testing rules.
