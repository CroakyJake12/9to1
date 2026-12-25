# D-0044: Write start surface and 1280px adaptation

Date: 2026-12-25. Product branch `product/v10.1-production`.

## Implementation

- Write start now shows the Write icon and `9to1 Write` name at the upper left and
  separate named `New`, `Open`, `Import` and `Templates` actions at the right.
  `New` creates the immediate blank draft (no chooser); `Open` uses the native
  `.9to1w` package picker and preserves the document identity (opens an existing
  library document by ID or saves a new package as a canonical local document);
  `Import` remains the separate conversion/import path.
- Added a `Search recent` field above the Recent list with live filtering on
  title, owning location and availability, and a clear no-match state.
- Recent rows now show name, version, word count, owning location
  (`This device · Write library`), modified time and availability
  (`Available` / `Recovered draft`). One click opens the selected document.
- Templates is always visible as a start action and section (with honest empty
  copy when no templates exist). Template files are refreshed at Write
  initialisation; saving a template from Document tools immediately lists it,
  the top Templates action opens a template chooser, and choosing a template
  starts a new draft from it.
- Start layout uses a wrapping heading action group and full-width cards so all
  actions, search and Recent content fit at 1280×800.

## Verified through the real product UI

- Guarded Release build of `Haven.Desktop.csproj`: exit 0.
- Real desktop X11 (`:98`, 1440x920 and resized to 1280x800), disposable
  mode-700 copy of QA profile43 (contains the real fixture document
  `QA Write Retest`):
  1. Start screen shows brand icon/name, New/Open/Import/Templates actions,
     Templates section, Search recent, and the Recent row with
     `4 words · This device · Write library · Updated … · Available`
     (`write-start-1440.png`).
  2. Typing `zzz` in Search recent showed `No documents match "zzz".`;
     clearing the field restored the row (`write-search-no-match.png`).
  3. Clicking the Templates action opened its menu (`No saved templates yet`);
     after opening `QA Write Retest`, navigating File > Document tools >
     Save as template, the template `QA Write Retest.9to1w` was written to the
     profile and appeared in the Templates section and menu
     (`write-template-saved.png`, `write-template-menu.png`).
  4. Choosing `New from 'QA Write Retest'` opened the editor with a new unsaved
     draft from the template.
  5. Clicking `New` created a blank untitled draft in the editor; clicking the
     Recent row `QA Write Retest` reopened it with its saved text.
  6. Resizing the window to 1280x800 kept the brand/heading, all four start
     actions, Templates card, Search recent and full Recent card visible without
     clipping (`write-start-1280.png`).

## Notes

- The Open button is wired to the native `.9to1w` picker. In this headless
  :98 session the platform `OpenFilePickerAsync` portal call did not return a
  dialog (the same platform picker path used by Import); the direct
  `OpenFromPathAsync` implementation is in place, while template and Recent
  open paths were exercised end to end. Remaining V10-REQ-00362 row overflow
  actions (Open in new tab/Pin/Remove from recent/Show in Files) are not added
  by this pass and should be checked separately.
