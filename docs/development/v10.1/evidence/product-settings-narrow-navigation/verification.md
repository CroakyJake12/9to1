# D-0086: Settings narrow Navigation button and hierarchy drawer

Date: 2026-12-25. Product branch `product/v10.1-production`.

## Implementation

- At narrow widths (<790 logical px) the Settings directory list is replaced by
  a compact header with a labelled `Navigation` button plus the existing
  labelled Back-to-Home control and search field; no inert current-page row is
  shown in the single-column layout.
- Clicking `Navigation` opens a bounded hierarchy drawer (320 px wide, max
  height 460 px, vertically scrollable) with a `Settings` heading, labelled
  `Close` action and the real expandable destination tree using the same
  directory actions. Selecting a destination closes the drawer and opens that
  page; typing a search query at narrow width opens the drawer with the
  filtered results. Returning to wide layout hides the drawer and restores the
  persistent sidebar.

## Verified through the real product UI

- Guarded Release build of `Haven.Desktop.csproj`: exit 0.
- Real desktop X11 (`:98`), disposable mode-700 copy of QA profile76, window
  resized with xdotool to 760×700:
  1. Window narrowed to 760×700: Settings header showed the labelled
     `Navigation` button, Back-to-Home control and Search settings; the page
     content remained usable with no clipped static directory row
     (`narrow-closed.png`).
  2. Clicking `Navigation` opened the bounded drawer with `Settings`, labelled
     `Close`, expandable groups and destination rows (`narrow-drawer.png`).
  3. Selecting `Appearance` closed the drawer and switched the page to
     Appearance (`narrow-selection.png`).
  4. Typing `notification` in Search settings opened the drawer with the
     filtered `Notifications` destination (`narrow-search-drawer.png`). No CUI
     action failure was logged.
