# 9to1 V10.1 product decisions

These are scoped owner amendments for local development, agreed on 25 and 26 December 2026. They take precedence over the earlier wording for the items below. They do not promote unrelated review-candidate clauses or establish implementation or release acceptance. Keep unresolved decisions and test results in the development record.

## Design authority and shared controls

The owner withdrew the supplied Atlas on 25 December because it is corrupted. Discard it as a design, implementation and acceptance reference. Retain historical files for provenance. Use current product decisions, the functional specification, the shared component architecture, the specified design references and the results of real interactions. The Files donor exception remains in place.

**Present · V10-REQ-02439 and V10-REQ-01798 to 01804.** Consolidate the document header, menu and editing rows into one split omnibar immediately below the Haven address bar. Give each section its own pill. Group the document menu, title, undo and redo on the left. Use the middle for insertion and tools that apply to the current selection. Group save status, Properties and Present on the right. Keep less-used commands accessible through grouped menus. Avoid overlays that obscure text or displace the slide as the selection changes. Notes start collapsed and can be opened without losing selection. Restore a user's saved preference.

**Floating AI.** Centre the floating AI bar horizontally in the available workspace, accounting for visible side panels and keeping notes, zoom and editing controls accessible. Its position follows the available workspace as panels open and close.

## Finding information and asking a question

**V10-REQ-02261 to 02264 · Haven address row.** Offer Explore, Web, Files and Ask in that order. Changing mode keeps what the user typed and never sends or navigates. On entering Ask, show the removable default app context described below. Ctrl+L focuses the editable address. Alt+1 through Alt+4 select the corresponding mode. Escape dismisses an offered suggestion before cancelling an edit.

New Tab always shows the search-type switcher. Other tabs return to it on focus to edit, including Ctrl+L. At rest, show the actual protocol and site information for web pages or the app icon and readable document or conversation title for app locations. End the bar with a heart for adding or removing a favourite. Restore the exact saved location through its original app, subject to the current profile and permissions. Never display internal route identifiers in place of a title. Hovering any part of the bar highlights the entire bar. Keep the Ask label in the switcher without a second Ask button beside it. Give each tab one hover surface including the close target, with a separate hit target for closing.

Place Home after Reload by default. From a web page, Home goes to New Tab in the same tab and keeps its privacy mode. From an application it opens New Tab without closing the app. Use comparable optical sizes for Back, Forward, Reload, Home, the bell and other navigation controls. Keep a small unread dot on the bell and provide the unread count through its accessible label. Use dedicated icons for Apps, Settings, Library and other named destinations. Give History a clock, Downloads a down arrow into a tray and Bookmarks a bookmark ribbon. Reserve the monochrome 9to1 mark for utilities without a dedicated icon. Selecting the leading icon on these pages identifies the page as a “Haven Utility”. Keep the heart for adding and removing favourites.

**Layout · s10.B.g.i.6.** Settings → Appearance → Layout and the toolbar shortcut open one editor. Let users move controls directly between a visual preview of the toolbar, overflow and available actions, including saved manual automations. Previewing never activates the command. Preserve keyboard and non-drag alternatives, undo, reset, cancel and explicit save. Keep recovery and essential account and navigation actions reachable. A click on a pinned automation requests exactly that action with its normal permission and review checks. Saving a button placement grants no permissions, changes no schedule and never activates a draft.

Recognise an explicit http:// or https:// prefix while the user edits the address and switch to Web immediately. Wait for submission to navigate. For a likely web destination such as example.com in Files, show a quiet, actionable Tab hint. Leave ambiguous text in the chosen mode and preserve normal focus traversal when there is no hint. Make these decisions locally and deterministically, without sending typed text to search, DNS or a model.

Enter in Ask sends the typed question to a new Spaces conversation. In an application tab, include that tab as a visible, removable reference by default, even when the wording is ambiguous. For example, a user asking about a presentation can see the Present reference before sending. In the absence of an app context, a general question carries no page by default. Offer @ references to permitted files, tabs, actions and connectors. Keep the user's removals through further typing. Resolve the referenced resource with its owner and recheck access at use. A reference alone never authorises an action. Do not silently include other tabs, groups, downloads or the whole workspace. Preserve a recoverable draft and explain any failure to open or send. Do not silently choose a provider or resubmit on reopening.

**EXP-BROWSE · first use.** Ask the user which browser engine should be the default on first use. Show the real availability of Firefox and Chromium. Preserve explicit tab choices, site preferences and saved defaults, in that order. If an engine is unavailable, retain the destination and offer explicit recovery. Never silently route to another engine. Both engines remain core scope. The ordinary desktop installation must provide working browser integration for all supported users without a developer session or account-specific security changes.

## Home and session restoration

**26 December · EXP-HOME, V10-REQ-02295 to 02307 and s3.B.a.i.8.** Explore is the main Home tab and the destination of an ordinary New Tab. Bring back the rest of a saved session where possible. Skip tabs known to have failed or become stuck. Preserve the underlying work and allow deliberate recovery. A healthy background tab waiting to load is still a valid tab. Load it when it becomes active, including when another tab closes.

Keep the default sidebar simple, in the order specified by s3.B.b.i.1. Use one editor for adding built-in destinations, installed apps, web and permitted app links, manual automations and files including HTML. Support editable names and icons. Show advanced choices when requested. Removing a sidebar entry changes its placement only. Run an automation only on deliberate activation, using its normal permission and review path. Restoring or arranging the sidebar never runs it.

Settings needs generous vertical separation between groups and enough space for each setting’s label and description. Use the same icon family, accent behaviour, hierarchy and spacing for Bookmarks and similar utilities. A Settings link opens the working destination with the current user’s data and permissions.

**Explore customisation.** Put Web Search, Ask AI and Search Your Content in one pill and animate the selected position. Respect reduced motion. Leave more space around the greeting, search and shortcuts. Offer helpful, dismissible suggestions for the active mode. Explore has its own visual editor with clock size and style, a live preview and controls for its background and page contents. Keep the shared Haven toolbar and sidebar configuration separate from the Explore page design.

When the user adds a local HTML file, retain a reference to that file. Open it as an interactive sandboxed tab without access to other files, app data or the network. Let the user relink it if it moves. A restored shortcut is never a command to open or execute its target.

## Authoring and navigation refinements · 26 December

- **EXP-PRESENT.** Remove the separate background behind slide thumbnails. Keep the authored slide backgrounds. Place a coloured state dot beneath the Save icon. Show the state and available save details in a tooltip. Give keyboard and assistive-technology users the same information.
- **EXP-BOARDS, EXP-WRITE and EXP-DATA.** Apply Present’s design principles to these editors. Keep controls appropriate to each app and selection.
- **EXP-CANVAS.** Keep frequently used controls easy to reach, with the main toolbar near the lower centre of the available drawing area. Include a usable colour picker and working drawing tools. Leave unfinished commands out of the working palette.
- **EXP-FILES.** The Windows Files donor is the reference for Files’ layout and navigation. Reimplement that presentation in CUI with the platform’s own operations and permissions. This confirms the December 20 Files-specific direction.
- **Shared CUI.** Use compact readable tooltips. Give each complete Library row a single, gently rounded background and each Settings destination a clear background. Centre text vertically in buttons and dropdowns, use evenly spaced menu rows with aligned labels and icons, and allow enough width to read the choices. Use a modern Appearance icon.

## Model control and active work · 26 December

**V10-REQ-00245 to 00253.** Keep a quick way to choose a model from the shared toolbar. Present the current model and activity in two vertically stacked floating panels. Keep the main selection easy to reach as the list of jobs changes. The selected default follows the signed-in user across applications and sessions. An ordinary new message in an already open conversation uses the new selection. Keep the model that started an existing job for that job, including its tools, pauses, resumptions and follow-ups needed to finish. Switching the default must leave other work running.

Show which models are active and what they are doing. Let the user open the associated session and pause, resume or stop work through that job’s own controls. Show the actual state after the operation. A model preference alone authorises no tool, action or access to another user’s work.

**Reasoning and work modes.** Put the slider immediately below the current model name. Changing it does not require expanding the model list. The selected model is shared across the profile. The requested effort and type of work belong to the current tab or, for one session that spans multiple tabs, to the shared session. Provide a configurable default. Apply the closest level the chosen model actually supports, and indicate when reasoning effort is fixed or unavailable.

| Stop | Label | Behaviour |
| --- | --- | --- |
| 0% | Quick Response | Reply |
| 20% | Careful Response | Reply |
| 40% | Thorough Response | Reply |
| 60% | Quick Task | Task |
| 80% | Complex Task | Task |
| 100% | Difficult Task | Task |
| ∞ | Autonomous Work | Work towards the objective until completion, a hard blocker or the user's Stop command |

Keep the admitted model and all user permissions and review requirements through the current job, including a continued objective. Changing effort for another session never retargets that job.

**Agent and Assistants.** Keep the Agent name and pointer. Start with all tasks the current user may see. Let the user limit the list to the current Space. The task service authorises each read and action. Standalone Linux installations can open the verified bundled Spaces app through the original profile and installation checks. A managed installation continues to use its authenticated owner. Use the shared conversation composer in Assistants. Keep a first conversation easy to start and keep configuration, files, saved drafts and task controls accessible.

**In-chat questions.** Selecting a clarification answer puts it in the composer for review and editing. Keep existing draft text. Only a separate Send action submits it.

**Shared panels.** Clicking outside Notifications dismisses it. An interrupted action should produce a notification without adding a full-width error row above the tabs or moving the workspace. A refused request to open a second tab must not prevent the original app from closing. Preserve genuine save decisions and unresolved work. Keep Notifications, the model controller, Dashboard and utilities consistent with the current shared menu and toolbar controls.

## Theme and font settings

**V10-REQ-00156 to 00165 and UI-02 · shared UI.** Show all nine built-ins at equal prominence. In the existing picker order these are Professional, Glow, Expressive, Frosted Glass, Bubble, Metallic, Retro, Western and Comic. Keep Create theme available. Expressive replaces Playful at its existing persisted identity. Continue reading legacy selections without losing personalised settings. Keep authored content, current selection, layout, open documents and undo history intact when switching.

All applications consume the shared 9UI implementation, including the existing CUI runtime. Themes control shape, type hierarchy, spacing, motion, surfaces, elevation and interaction feedback. Honour accessibility preferences, explicit font choices, reduced motion and high contrast across themes.

- Expressive follows the official Material 3 Expressive components and motion system, with subtle environmental lighting on readable surfaces.
- Professional follows Unsloth Studio. Use flat, bold accent colours, with consistent primary, secondary, tertiary and negative actions. Vary their lightness with the appearance. Brighten the fill smoothly on hover and give clicks brief tactile feedback without moving nearby content. Filled controls have no decorative outline. A text-only button reveals an accent outline radially on hover. Preserve keyboard, validation and high-contrast cues. Carry the active accent through tabs, selections, switches and primary actions. Subtly darken inactive tabs and the search-type control over the chrome. Keep the neutral background planes visibly distinct and close in tone, both responsive to contrast. Use much less environmental influence than Expressive.
- Glow keeps its accent-derived continuous gradient, raised filtered panels, fluid control transitions and animated hover rims. The user can customise or disable background animation. Turning it off retains the same static field.
- Retro follows OpenCode and T3 Code with defined regions, precise alignment, restrained motion and sharper corners. Retire the old-display styling direction. Avoid CRT effects, scanlines and pixel fonts.

Resolve one background field for each window. Use cached accent and wallpaper colours for Expressive and Professional, with limited in-app filtering for raised surfaces. Do not capture the screen. Keep foreground text and controls crisp. Provide opaque, readable high-contrast surfaces.

**Fonts.** Settings has one Fonts destination, also reachable from Personalisation beside accent colour. People can set the heading, body and code families independently and add fonts to one shared catalogue available in Write, Present, Games, CUI and other applications. The catalogue lists installed fonts and files the user has added locally to 9to1. Adding a file does not install a system font or upload it. All themes default to Montserrat for headings and body, with a shared monospace code family. Explicit choices persist across theme changes and restarts. Changing interface fonts does not rewrite authored content.

## Shared workflow behaviour

**Interface density and icons.** Use spacing and alignment to group controls, reserving additional visible surfaces for actual separation. Keep headings stronger than menu labels. Use the same hierarchy, spacing and interaction patterns in Settings and utilities such as Bookmarks, History and Downloads. Make the upper rows compact, give Recent chats a denser desktop list and preserve accessibility scaling. Use a consistent rounded vector icon family at legible sizes in place of character-based controls. Agent uses a pointer cursor. Keep the hosted chat title, Temporary switch and tools aligned in one row while space permits. The shared picker owns model status.

**V10-REQ-00458 and s4.B.a.i.3 to s4.B.a.i.6 · composer.** Preserve the single-row resting form and expand smoothly when the user focuses the input. Keep Attach on the left, the approval control before the action carousel and the existing rotating action stack beside Send. Reveal formatting and emoji controls in the expanded form. Use controls comparable in size to the address row, with a small even inset below them. Keep the composer and its menus on their own layer so the transcript stays put. Hover and typing use a faint accent tint without a decorative outline. Preserve high-contrast and reduced-motion preferences.

Group related profile actions and disclose advanced tools progressively. The profile Resource monitor expands in place and uses measured runtime data (V10-REQ-02668). Keep Task activity separate. Balance the shared composer at narrow and wide widths and reduce attachment-menu bounce. Show progress only for observed work and preserve cancellation and recovery. Measure delays at the source.

**Closing the app.** Use the current theme and display preferences in recovery. Handle a missing destination at the point of navigation. Only unresolved close work should interrupt shutdown. Keep an ordinary save refusal distinct from a final shutdown failure. Offer only actions that are still available. Preserve the real failure and never claim an unclean exit succeeded.

A deliberate first-party user action is normally sufficient consent for the exact local operation selected. Avoid a second permission prompt for that action. Keep a separate user decision for third-party connections and any change that may expose the user’s data to a third party. Preserve genuine data-loss warnings and save decisions. Keep the canonical permission check at execution. Identify genuine user intent through a trusted action path. Keep AI actions bound to their authorised principal, scope and lifetime across delegation, retries and app transitions.

Use permission-checked resource references, shared events, registered actions, durable work, provenance and inspectable receipts for cross-application work. Preserve context and allow users to recover interruptions without repeating effects. The discussion-to-game example is illustrative and does not define a special integration.

## Application consistency and interaction

Use one shared set of controls across the shell and applications, including Mesh Manager, Build, Games, Settings and drop-down menus. Preserve access to working commands and error recovery. Support context menus for relevant selections, including inserting a row and adjusting its height in Data. Keep equivalent actions reachable with keyboard and touch. Measure latency when opening or switching views. Motion should preserve focus and layout, respond immediately and honour reduced motion.

Verify existing applications through actual work before widening the feature set. The next priorities in order are Voice and Vision, then Train, Connect and Planner, then the Create suite. Android phone and tablet integration with the authenticated desktop mesh runs in parallel.

## Assistant profile and conversations

The icon rail is the Space switcher by default. Only show a dropdown beside the Space heading when the user has turned the icon rail off. Assistant and Chat history rows need visible separation. Keep the three-dot menu inside the assistant row on hover, focus and touch. Its single destination is View profile.

Use the base Chat conversation presentation and composer. User messages align right and replies left. Assistant-specific controls use the real conversation owner. Display the avatar, name and description on the profile, then Chats, Activity and Outputs. Group work by date with source status and open the originating conversation. Only show artefacts actually produced by the assistant. Put the shared composer below the scrolling list so it can start new work. Do not repeat New chat and New task buttons on that page.

Use an individual, modestly rounded surface per chat. Protect the original Main thread. Let the user choose another active ordinary chat as primary. Moving a secondary chat to Trash is reversible through Restore. Use the accent for Make primary and for the Primary marker, the negative action colour for Move to Trash. Icon choices are Avatar, Image and Flat Icon. The Aa highlight is a small circle centred in the existing input control. Floating controls should dismiss when clicking elsewhere without stealing subsequent input.

Ubuntu setup should install Browse for all accounts. Explain any administrator authentication at setup. Never disable the browser sandbox or change global kernel policy. Keep platform installation separate from user data and test the ordinary desktop launch.

## Source record

The starting document is the 18 December V10.1 Platform Specification, SHA-256 `c4d75635d84f2d5fc3ad54ff5eb27a9f6d91aa393ee569255086702fa87d6a9d`. The December 20 ordering and Files donor exception remain in effect. The December 25 decisions come from the three owner briefs and the replies on picker visibility, window lighting, Fonts, Ask and browser engine selection. The 26 December follow-ups cover the Professional reference, icon and button samples, composer states and positioning, interface density, address focus and favourites. The later request to remove the redundant Ask button supersedes the earlier placement, retaining its label in the mode selector. Later decisions on 26 December cover assigned utility icons, updates to the shared menus, a central model controller, task continuity, the next ordinary message, editable clarification answers and browser availability for every user. Later directions cover per-session effort with a configurable default, the local action boundary, Agent, bundled Spaces, the shared Assistant composer, cross-app menus, performance, Android and the application sequence. Review and acceptance evidence belongs separately in the workstream register.
