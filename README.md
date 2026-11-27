# 9to1

9to1 brings its apps, documents and Spaces into Haven, a native desktop host with a shared tab strip. Home owns app discovery, Dashboard and global settings. Spaces owns conversations, Study and Space Builder. The product also includes web and device delivery targets.

The current owner-supplied Agent reference is **9to1 Spec (v6), populated tab `s4 Agent`**, together with **Interface Atlas v5.2**. That tab covers shared Spaces architecture and all eight core Spaces: Chat, Agent, Assistant, Study, Research, Shopping, Translate and Roleplay, as well as Voice & Vision, Train and embedded Agent use. The other eleven v6 tabs were empty in the inspected snapshot. Apply the populated requirements within their scope; consult the retained approved references for areas that have not been replaced. [Current authority, exact source identities and scope](docs/specification/owner-references/2026-11-27-v6-agent-atlas-v5.2/README.md)

The [22 November specification and Atlas v4 register](docs/specification/owner-references/2026-11-22-atlas-v4/README.md) and earlier takeover records remain historical evidence. The current development checkpoint does not establish complete v6 coverage, complete legacy-interface removal or independent-development readiness. [V6 implementation and independence readiness](docs/development/v6-independence-readiness-20261127.md)

## Work on the desktop app

Read the current contributor instructions, then find the production route before editing. Haven composes the native Browse workspace, Home and app owners in `9to1 Workspace/shared/src/Haven.Desktop/`. The shared tab strip lives in `9to1 Workspace/Browse/NativeUI/UI/BrowseWorkspace.cui`. Home’s Appearance controls are authored in `9to1 Workspace/Home/UI/Home.cui` and use the Home preference service. [Contributor instructions](AGENTS.md)

The checkout’s root build entry is `eng/9to1.ps1`. Native desktop development on the owner’s PC uses a serial guarded build, an immutable self-contained publish and the managed development profile. Use the preview procedure to identify the exact candidate and inspect it on screen. [Development workflow](docs/development/workflow.md) · [Native preview](docs/development/live-preview.md)

## Source map

| Location | Responsibility |
| --- | --- |
| `framework/CUI/` | UI language, native runtime, material roles and accessibility |
| `9to1 Workspace/` | App implementations, native host, shared services and owning tests |
| `apps/` | Web and standalone app hosts |
| `cloud/` | Connected services and their deployment-specific configuration |
| `9to1 OS/` and `9-1 OS (Android)/` | Device and platform delivery |
| `docs/specification/owner-references/` | Dated owner materials and their provenance |
| `reference/` | Retained upstream and historical material |

A feature’s evidence belongs to the revision, host and interaction actually checked. Use the requirement register for outstanding work, the applicable build or interaction tests for implementation evidence, and native captures for visual comparisons. Preserve upstream licences and original attribution. [Third-party notices](THIRD_PARTY.md)
