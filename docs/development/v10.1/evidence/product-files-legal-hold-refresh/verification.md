# D-0049: same-session legal-hold release refreshes Files purge gate

Date: 2026-12-24. Product branch `product/v10.1-production`.

## Change

`JsonState<T>` now detects an external committed change to its backing file
(write stamp/length) before the next read and reloads the committed canonical
state. This lets an externally committed policy change (for example the V10
maintenance CLI's `hold --hold off`) be observed by the already-running product
runtime without relaunch, while our own persisted writes keep their current
state and in-process mutation semantics.

## Verified through the real product UI

- Guarded Release build of `Haven.Desktop.csproj`: exit 0.
- Real desktop X11 (`:98`, 1440x920), disposable profile `d0072`:
  1. Files > Boards > New folder `QA Hold FixQA Hold Fix` created via approval.
  2. Selected folder > Actions > Move to Trash with approval; opened Trash.
  3. Ran the canonical V10 CLI `hold --hold on` for
     `files:a55b81bd-f181-4b0b-b22d-ef583a1eef56`.
  4. Trash > selected folder > Actions > Delete permanently: correctly blocked
     with "Delete permanently is blocked by legal hold. The item remains in Trash;
     release the hold or retention policy before permanent deletion."
     (`hold-on-delete-blocked.png`).
  5. Without relaunching, ran `v10 hold --hold off` for the same resource (output
     `hold released ... policy=verify-legal-hold`), then repeated Trash > selected
     folder > Actions > Delete permanently: the purge approval dialog appeared
     (`hold-off-purge-approval-same-session.png`).
  6. Accepted once; Trash became empty and Files reported `Files updated.`
     (`purged-trash-empty.png`).
