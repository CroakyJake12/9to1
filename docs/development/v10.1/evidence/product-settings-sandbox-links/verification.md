# D-0063: Sandbox destination links

Date: 2026-12-25. Product branch `product/v10.1-production`.

## Implementation

- Added `V10SandboxSettingsService`, which reads the canonical
  `runtime.SandboxSettings.OpenPageAsync(new SandboxPageRequest(), OwnerContext)`
  contract and projects its message, supported boundaries and destination links
  without creating a sandbox or activating a test.
- Added the `Sandbox destinations` CUI section to Settings > Sandbox
  (`HomeSettingsDestinationPage.Sandbox.cs` / `HomeSettings.cui`), showing the
  canonical message, supported boundaries and direct `Open` actions for
  `Agent test permissions`, `Command review`, `Virtual Device` and
  `Shared permission registry` with their recorded descriptions.
- Opening Agent test permissions or Shared permission registry selects the
  existing Permissions & trust registry; Command review navigates to the
  Terminal/app route; Virtual Device navigates to its app route. Refusals are
  reported honestly in the section status line.

## Verified through the real product UI

- Guarded Release build of `Haven.Desktop.csproj`: exit 0.
- Real desktop X11 (`:98`, 1440x920), disposable mode-700 copy of QA profile76:
  1. Settings search `sandbox` -> Sandbox result -> Sandbox page showed the
     `Sandbox destinations` card with all four direct links, canonical
     boundary message (`Local only, Managed sandbox`) and no CUI action failure
     (`sandbox-destinations.png`).
  2. Clicking `Shared permission registry` Open navigated to Settings >
     Permissions & trust with the real Guardian grants and review history
     (`shared-registry-opened.png`).
  3. Returning to Sandbox and clicking `Command review` Open produced the
     destination status `Opened Terminal for command review.`
     (`command-review-open.png`).
