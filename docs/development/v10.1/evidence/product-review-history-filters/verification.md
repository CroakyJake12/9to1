# D-0056: Review history time/scope filters and receipts

Date: 2026-12-25. Product branch `product/v10.1-production`.

## Implementation

- `V10GuardianReviewView` now carries the recorded `OccurredAt` timestamp
  alongside its existing scope, decision, decision-maker, outcome and receipt
  detail.
- Settings > Security & Privacy > Permissions > Review history now shows:
  - an explicit **Time range** filter: `All time`, `Last hour`, `Last 24 hours`,
    `Last 7 days`, `Last 30 days`;
  - an explicit **Scope** filter generated from the scopes recorded in the
    Guardian review history, with `All scopes` plus each recorded scope;
  - a summary (`Showing X of Y recorded review and grant decision(s).`), an
    honest empty message when filters exclude every entry, and a `Clear filters`
    action while a filter is active.
- Filtering uses the snapshot time and exact recorded scope; hiding a selected
  entry also clears that selection so a hidden receipt cannot remain expanded.
  Opening a visible entry still expands its recorded receipt and never revives
  an approval.
- The Permission activity catalog link/Home Events gap was completed separately
  in D-0077 (`6e3ffe385`).

## Verified through the real product UI

- Guarded Release build of `Haven.Desktop.csproj`: exit 0.
- Real desktop X11 (`:98`, 1440x920), disposable mode-700 copy of QA profile67
  (4 recorded grant decisions across multiple grants, 125 audit events, audit
  chain verified):
  1. Opening Review history showed both filter controls, `All time` and
     `All scopes` selected, `Showing 4 of 4 recorded review and grant
     decision(s).` and the recorded Grant revoked / Grant issued entries
     (`review-history-filters.png`).
  2. Choosing `Last hour` selected that range, revealed `Clear filters`, showed
     `Showing 0 of 4 ...` and the empty message `No recorded reviews match the
     current time and scope filters.` (`last-hour-empty.png`).
  3. Choosing `Last 24 hours` restored the 4 entries (`last-24h-restored.png`);
     choosing the `local/main` scope chip selected it (`scope-filter-selected.png`).
  4. `Clear filters` restored `All time` / `All scopes` and the full list
     (`clear-filters.png`).
  5. Selecting a review row expanded its recorded receipt (`Event aud-… ·
     recorded 24 Dec 2026 23:53 · outcome revoked · scope local/main`) without
     re-running the action (`review-receipt-expanded.png`). No CUI action failure
     was logged.
