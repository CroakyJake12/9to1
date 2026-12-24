# Settings Sandbox help, review history visibility and narrow-save selection

Date: 2026-12-24. Product branch `product/v10.1-production`.

Ported the small product/interface remediation from interface Waves 4-8 onto the
product branch:

- Sandbox permission help now explains the actual selector levels:
  `Ask`, `AutoSafe` and `FullAccess` for Files, Commands, Browser and Device use.
  Verified on :98 1440x920 Settings > Security & Privacy > Sandbox
  (`sandbox-honest-help.png`).
- Permissions Review history now presents its panel immediately below the
  Permissions & trust header when opened, with selected state and recorded grant
  decisions visible without scrolling to the bottom of the page. Verified by
  opening Settings > Permissions and clicking Review history (`permissions-review-history.png`), showing the actual `Grant issued` entry and audit summary.
- Narrow-save now selects the replacement narrower grant of the same caller when
  the previously inspected broader grant is revoked by the save (ported selection
  logic; independent interaction verification of grant narrowing remains with QA).

Remaining: the legacy Settings Permission activity catalog link to Home Events
still derives activity only from HomePermissionRequest records, so V10 audit
events are not listed there. Recorded separately in the shared register.
