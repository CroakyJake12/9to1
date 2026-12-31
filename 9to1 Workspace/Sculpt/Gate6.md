# Sculpt and embedded editing

This is a Gate 6 interface proposal for V10.1-R2 CAP-SCULPT (01638–01658). There is no active Sculpt route, engine attachment, donor selection or renderer in this change.

## Ownership

Use one document session for the standalone editor and the embedded tool mode. Both mount the same 9UI scene through the host. The host supplies the active profile, approved document identity and renderer lease. Closing a viewport releases only its attachment. The last close asks the document owner to finish or abandon pending work before releasing the session.

The native Blender document owns object, collection, mesh, UV, material and linked library identities. Games owns references and instance overrides. Keep the native project and dependency graph intact through save and restore. Link retains the source identity. Append makes an explicit independent copy with provenance. The viewport consumes the shared UE6 rendering service for both hosts. Never infer asset identity from display names, paths or exported geometry.

## Proposed boundary

| Operation | Inputs | Owner result |
| --- | --- | --- |
| Attach | Original read context for the native document, requested scene and optional destination reference | Existing session identity, source revision and capability set |
| Inspect | Session, stable selection and host viewport | Matching outliner, properties, referenced revision, available revision and dependency warnings |
| Preview gesture | Session, target data block, coordinate space and pressure samples | Transient edit owned by this gesture. Escape discards the preview. |
| Commit gesture | Original write context, expected revision and preview identity | One undoable change with a new revision. A stale target retains the draft for review. |
| Review update | Source identity, pinned or follow-source policy, destination revision and instance overrides | Explicit diff with conflicting local overrides and missing dependencies |
| Accept update | Reviewed diff, exact source and destination revisions and authorised destination write | Updated existing reference and recoverable previous state. Pinned references require an explicit revision change. |
| Checkpoint and restore | Native project revision, affected block identities and approved write | Recoverable new current revision retaining the prior checkpoint |
| Detach | Host attachment and owned pending work | Confirmed release, or a retained session and actionable recovery |

Use Haven.Application's original canonical read and write contexts. The issuing service revalidates the authenticated actor, issuer binding, resource scopes and revisions before each materialisation or mutation. Recheck at commit. A viewport lease, scene selection, model tool request or cached decision never grants write authority. Model operations use the existing Clean Core approval and audit path. The descriptive V10 workspace records supply no engine capabilities or accepted state.

## Gate 6 integration checks

At Gate 6 entry the coordinator records the authorised engine revision, build inputs, licences and distribution boundaries. Keep engine interfaces private until that review and actual attachment. No engine pin is proposed here.

Verify both hosts with the same disposable native project, including linked and appended data. Exercise an object rename, numeric transform, cancelled pressure stroke, committed stroke, undo, native save, restart and checkpoint restore. Verify both viewers retain the same scene identities, UVs, material bindings, lighting and camera framing. Change the source while an embedded edit is pending. Check pinned and follow-source behaviour separately, inspect conflicts, decline an update, then approve an update without duplicating the reference. Revoke access during a pending preview and verify that no mutation commits. Check both close orders. Save, export, render and bake require separate receipts.
