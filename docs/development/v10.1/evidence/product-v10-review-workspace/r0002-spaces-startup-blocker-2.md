# R-0002 Spaces startup check after D-0042 fix

**Candidate:** product branch `3d98d507d` on platform main `01f0605f3` (includes D-0042 platform fix `4a34104d4`).
**Environment:** brand-new isolated profile `HOME=/tmp/opencode/haven-r0002b-home`, `HAVEN_DATA_DIR=/tmp/opencode/haven-r0002b-profile`, private Xvfb `:98` + Openbox.

- Completed onboarding **Continue locally**, opened Files (provisioning `/tmp/opencode/haven-r0002b-home/Documents/9to1`), then opened Spaces from Apps.
- Spaces rendered the native startup error card instead of a New chat workspace:

> **Couldn't open Spaces**  
> The original native app could not finish starting. Its owner is retained.

- On the earlier restored-tab attempt in the previous profile, Spaces showed: `The calling thread cannot access this object because a different thread owns it. Its route is retained; reopen it from Home.`
- Therefore no fresh-profile task workspace could be reached for R-0002 canonical Action Log / Assumptions Bank UI acceptance.

Recorded as **D-0043** (high, owner platform-engineering). Evidence: `r0002-spaces-owner-retained.png`.
