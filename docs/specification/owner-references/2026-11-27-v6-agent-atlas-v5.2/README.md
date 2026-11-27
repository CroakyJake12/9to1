# Current Agent authority: v6 specification and Atlas v5.2

The current owner-supplied references are **9to1 Spec (v6), populated tab `s4 Agent`**, and **Atlas v5.2**. This register records their scope and inspected identities. Implementation and acceptance belong to the separate [readiness checkpoint](../../../development/v6-independence-readiness-20261127.md).

## Scope and precedence

The populated Agent tab covers shared Spaces architecture, **all eight core Spaces**, Space creation/discovery, Voice & Vision, Train, global Agent components and Controls, the Model Picker and embedded Agent use. The other eleven document tabs contained a single newline in the inspected snapshot.

Apply current owner instructions and populated v6 requirements to the covered flow, with Atlas v5.2 as its design reference. Earlier approved material remains applicable where that scope has not replaced it. Preserve its original date and status, including the [22 November four-volume specification and Atlas v4 bundle](../2026-11-22-atlas-v4/README.md). Atlas example records and transitions are design evidence.

## Source identities

### Behaviour: 9to1 Spec (v6)

| Field | Inspected identity |
| --- | --- |
| Owner document | [9to1 Spec (v6)](https://docs.google.com/document/d/1nOsqSQ408b48t2o1WKHJwui0mVYyWcXIzdeJLEZKKPI) |
| Document ID | `1nOsqSQ408b48t2o1WKHJwui0mVYyWcXIzdeJLEZKKPI` |
| Populated tab | `s4 Agent`, tab ID `t.pefxiu8lc8ex` |
| Observed Drive update | `2026-11-27T17:15:31.195Z` |
| Read-only snapshot recorded | `2026-11-27T17:21:21.798475+00:00` |
| Native paragraph records | 360 |
| Extracted UTF-8 text | 224,077 bytes |
| Extracted-text SHA-256 | `f424b9cf96e6ede5f4cae8437abd10418d2368d4c880797301b28a5ada9204b5` |
| Observed Google Docs revision | `AHj4eMSulTxXLxtXc5vm9YHj4HDlWV-uEGaZzkgWdtYz5LN_sRoc808ouPT8y4n3noW-Ewa3uJxvJl8jI_QX_uPe0ACuSSzK09Dh8jHrDfE` |

The inspected metadata, structure and text exports are `agent-spec-metadata.json`, `agent-spec-structure.json` and `agent-spec-readonly.txt` under `/workspace/scratch/1a5ebe3c0616/v6-reference/`. The text checksum was recalculated. Later reads of the editable owner document need their own revision and checksum.

### Design: 9to1 Atlas (v5.2).html

| Field | Inspected identity |
| --- | --- |
| Owner file | [9to1 Atlas (v5.2).html](https://drive.google.com/file/d/1eLqUrQ_gCKBoWdeiAykZE6fwp4NOZHAR/view) |
| Drive file ID | `1eLqUrQ_gCKBoWdeiAykZE6fwp4NOZHAR` |
| Observed Drive modification | `2026-11-27T17:15:55.599Z` |
| Read-only export | `v6-reference/atlas-v5.2-drive-readonly.html` in the continuation scratch directory |
| Size | 18,748,424 bytes |
| SHA-256 | `d105c505626125be84ac15d8f21d0a9367f0891fa68abc9bfad067d7f208471e` |
| Effective review banner | `Editable Atlas · v5.2 / 27 November 2026` |

The HTML retains earlier v5/v5.1 titles; the later `atlas-round3-finalize` script installs the effective v5.2 banner and training entry.

The earlier owner attachment remains a separate input:

| Field | Earlier attachment |
| --- | --- |
| Filename | `9to1_Interface_Atlas_v5_Editable(1)(1).html` |
| Local source | `/workspace/scratch/1a5ebe3c0616/upload/9to1_Interface_Atlas_v5_Editable(1)(1).html` |
| Effective Agent-completion edition | v5.1 |
| Size | 18,554,055 bytes |
| SHA-256 | `26913f0ab7f7c4be4840e9beb3b23b41a6098a37d2b0462d36e1597eb438e784` |

Both Atlas checksums were recalculated. `v6-reference/atlas-v5.2-difference.json` records the comparison: shared Agent designs are preserved, with later training/adapter/inference coverage and review chrome.

## Core Space requirements and stable identities

The authoritative headings are `s4.B.a.ii.1` through `s4.B.a.ii.8`. The current [Spaces model](<../../../../9to1 Workspace/Spaces/SpacesModel.cs>) retains the existing scope and destination identities while changing presentation names:

| v6 Space | Requirement heading | Existing scope key |
| --- | --- | --- |
| Chat | `s4.B.a.ii.1` | `spaces.chat` |
| Agent, formerly Tasks | `s4.B.a.ii.2` | `spaces.tasks` |
| Assistant | `s4.B.a.ii.3` | `spaces.agent` |
| Study | `s4.B.a.ii.4` | `spaces.study` |
| Research | `s4.B.a.ii.5` | `spaces.research` |
| Shopping | `s4.B.a.ii.6` | `spaces.shopping` |
| Translate | `s4.B.a.ii.7` | `spaces.translate` |
| Roleplay, formerly Experiences | `s4.B.a.ii.8` | `spaces.experiences` |

In particular, the existing `SpaceScope.Agent` / `SpacesDestinationKind.Agent` owns **Assistant** data. A display rename must preserve those owners, registered IDs, stored records and custom Space names/icons.

## Applying the reference

Shared navigation is `s4.B.a.i.1`; conversation tools are `s4.B.a.i.2`; composer and permission behavior is `s4.B.a.i.3–6`. The readiness record maps intervention, Controls, runtime and independent-development requirements to current owners and remaining work.

Atlas v5.2's density patch is selector-scoped: matched page and section titles use weight 900, section labels 750, commands/navigation 700, selected navigation 800 and dialog headings 850. Applicable ordinary controls retain 36px desktop and 44px mobile targets. Protected content and the existing composer, permission-picker, message-menu and floating-panel controls are excluded from the broad rules. Preserve those authored role and exclusion boundaries in native CUI.

## Evidence boundary

The [readiness record](../../../development/v6-independence-readiness-20261127.md) separates source, executed checks, native observations and unresolved owners. Exact results belong to their candidate. Atlas previews and headless checks do not establish complete v6, real-model quality, live-service or release acceptance.
