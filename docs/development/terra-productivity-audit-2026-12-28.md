# Productivity candidate audit, 28 December 2026

Status: corrections required; not a full UI acceptance. Reference: owner defect attachment and the approved 9to1 design standards. Source revision under test: `9a7a568f4bfcd18907632d1740010b99c4b01953` (Planner functional checks also performed at parent `a7e931102`). All interactions used disposable profiles on private Xvfb, not the user's live data. Owner: Terra productivity lane.

## Build
Guarded Release desktop build at 9a7a568f4 passed (exit 0, 164.8s, 8 GiB floor, minimum available 32,816 MiB). A build is not visual or functional approval. No source test suite was added or run.

## Planner
Functionally verified in the actual app: clicking the body of a date tile opened that day; selecting a calendar changed its view without turning it off; a locally owned Sample calendar was created and selected. The page-scoped editor overlay preselected that calendar and focused the title. A background calendar click was blocked, Tab and reverse Tab stayed within the overlay, and Escape closed an unchanged draft and restored focus. A Sample event was saved and appeared at 10–11; reopening the same disposable profile retained the calendar and event. [Cold reopen](evidence/terra-productivity-20261228/planner-cold-reopen.png). This is page-scoped, not a proven shell-wide modal. Full keyboard/accessibility, other event types, responsive sizes and visual audit remain open.

## Boards
On 9a7a568f4 the actual [sidebar add menu](evidence/terra-productivity-20261228/boards-sidebar.png) and [toolbar insert menu](evidence/terra-productivity-20261228/boards-toolbar.png) rendered semantic icons. Selecting Paragraph added a [second block](evidence/terra-productivity-20261228/boards-paragraph.png). Other menu actions, supported sizes and full UI audit remain open. Shared Boards/Write text-formatting foundation remains unimplemented: their native note-block formatting models are still distinct.

## Canvas
The app's output lacked `cakeos_canvas_rnote_poc`; a previously built local library with all 20 source inputs matching this candidate, matching receipt hash and required exports was supplied only through the private process LD_LIBRARY_PATH. Canvas then opened its library. Choosing a newly created owner-only empty disposable folder via the native chooser produced `Directory must exist (Parameter 'fileSystemInfo')`; exact picker-returned path was not instrumented, so the cause is unconfirmed. A retry through the typed parent path also failed. No broad or real folder was selected. Infinite canvas creation, eraser rendering/function, drawing latency and AI-toolbar overlap remain unverified; source changes alone do not establish a fix. Native library packaging is a separate blocker.

## Close and audit limitations
After the Canvas setup error, the app's close screen reported the same directory error. The disposable app was explicitly force-quit after recording it; clean shutdown is not verified. Prior close testing without the native library reported its missing dependency. A smaller supported window and the complete design-reference comparison were not verified. No overall score is assigned because applicable categories and supported configurations were not fully audited. No interface is marked fully verified.
