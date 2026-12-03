# 9to1 Spec (Latest v7 Draft)

Status: living draft; not a release or implementation mandate. V7 prioritises usability and quality of life. This repository file tracks agreed V7 amendments; the full native document is a separate copy of 9to1 Spec (Latest), including its 13 original tabs. Inherited approved requirements remain unchanged except where explicitly amended. Unagreed brainstorming is not normative.

## 2026-12-03 — Universal address bar

s3.B.a.ii.2 - Universal address modes (V7 draft; agreed 3 December 2026). The leading mode chip will offer four labelled choices in this order: 🧭 Explore, 🌐 Web, 📁 Files and ✨ Ask. The current selection will be marked. Changing mode will preserve typed text and will not immediately navigate or submit. Explore will be the first-time default; users may configure their default or remember the last-used mode. Explore searches across the entire 9to1 ecosystem, including applications, settings, resources and recognised web destinations, and resolves natural-language intent to the appropriate destination. For example, “I want to build a game” opens Games and “YouTube” opens youtube.com. Prefer deterministic matching and routing for known destinations; use AI interpretation when intent is ambiguous or complex. Present meaningful suggestions and disambiguation rather than guessing an unavailable destination. Web navigates directly to a valid web address and otherwise searches using the user's selected search engine; offer history, bookmark and search suggestions without requiring AI interpretation. Files searches permitted local files, connected cloud storage, project resources and native 9to1 documents, with relevant location, modification information, previews and contextual actions where supported. Ask submits a question or instruction to the AI through the appropriate Agent entry point, including supported agentic workflows; switching mode alone never initiates a request. Haven is the name of the host application, not the AI. Ctrl+L focuses the address bar, Alt+1 through Alt+4 select Explore, Web, Files and Ask respectively, and Escape dismisses suggestions (otherwise retaining the existing draft-cancellation behaviour).

### Terminology

Haven is the 9to1 host application, not the AI. Use AI, assistant, Agent, or the appropriate model name for intelligence features rather than calling the AI Haven.

## 2026-12-03 — Unified New Tab and personalised navigation

s1.B.a.i.1 - Haven. Haven provides web browsing, application hosting, tabs, addresses and access to shared management surfaces. New Tab is a customisable Home environment whose default landing destination is Explore; the former separate New Tab and Explore pages are unified. The default sidebar contains Explore, Briefing, Dashboard, Apps, Models, Assistants, Your Devices, Settings and Account. Dashboard alone owns Home widgets and their layout. Haven's shared installed core remains available to standalone apps that need its services.

s3.A.iii - Clear navigation. New Tab and Explore share one destination; legacy routes resolve to Explore. Home destinations otherwise retain canonical routes. Back, Forward, tab switching, opening a destination and searching within an application remain different operations. A failed destination remains identifiable with a recovery action.

s3.B.b.i.1 - Shared New Tab sidebar (V7). Default entries in order, with group separators: Explore, Briefing, Dashboard; Apps, Models, Assistants, Your Devices; Settings, Account. Explore, Apps, Settings and Account cannot be removed; Briefing, Dashboard, Models, Assistants and Your Devices can be removed from the sidebar without deleting underlying data. Explore is the default destination when a new tab opens. There is no separate New Tab sidebar entry. Retain full-row selection, seamless background, consistent icons and upright typography.

s3.B.b.i.2 - Navigation semantics. Each sidebar entry opens its canonical destination in the current host context. Your Devices opens 9to1 Mesh device management. Settings and Account open their existing owners. Models and Assistants open their existing canonical destinations. Files, Library and Specialists remain reachable via their canonical routes; absence from the default sidebar does not remove these capabilities.

s3.B.b.i.4 - Control your New Tab. Provide a control for adding custom and pre-built sidebar tabs, removing optional tabs and restoring default navigation. Preserve the user's saved selection of destinations across new browser tabs and restarts. Custom-tab types and detailed editing interactions remain to be specified. Removing a placement does not delete its destination or data. Dashboard layout and Explore shortcut settings remain independent.

s3.B.b.ii.1 - Default composition. Explore replaces the old separate New Tab and Explore pages. Its centrepiece is a prominent local-time clock, optionally accompanied by the date, with a randomly selected welcome message below instead of a 9to1 wordmark. Examples include Good morning/afternoon/evening, What should we work on? and Ready when you are. Time-specific greetings must match local time. Choose from a predefined pool when opening a new tab, avoiding immediate repetition and unnecessary inference.

s3.B.b.ii.2 - Search modes. Above the central search field expose Web Search | Ask AI | Search Your Content. Web Search opens valid URLs or uses the selected search engine. Ask AI submits questions or tasks to the appropriate AI entry point. Search Your Content searches permitted files, projects, conversations and other accessible personal resources. Preserve typed text on mode changes and show mode-specific suggestions. This page-level selector is distinct from the global four-mode address bar defined in s3.B.a.ii.2.

s3.B.b.ii.3 - Shortcut cards. Each shortcut will have an icon or chosen artwork, a readable label and the correct destination. Activating its main area will open that target. In edit mode, a trailing menu and movement controls will appear without covering the label; Remove shortcut will remove only that placement. A missing target will remain repairable and will not be substituted with an unrelated app.

s3.B.b.ii.4 - Customisation. Remove all New Tab widget pickers, layout presets and widget configuration. Retain shortcut customisation and appearance controls. Dashboard exclusively owns configurable Home widgets. The fixed Explore clock and greeting are page identity elements, not Dashboard widgets.

s3.B.b.ii.5 - Background. Users may choose a supported background or upload an image. The chosen background persists across the New Tab environment and subsequent new tabs and restarts. Preview changes, handle unavailable images with a recoverable fallback, and retain independent Dashboard widget layout preferences.

s3.B.b.ii.6 - Contextual content. Web Search shows pinned and suggested sites; Ask AI shows suggested questions and prompts; Search Your Content shows recent and suggested files and content. Suggestions are contextual, permission-aware and dismissible, with personalisation controls. Selecting a suggested prompt prepares it for editing rather than automatically executing it.

s3.B.b.ii.7 - Shortcut editing. Retain add, remove, edit and reorder controls for shortcuts, with drag and keyboard alternatives. Removing a shortcut removes only its placement, not its target. Widget resizing and placement are available on Dashboard only.

s3.B.b.ii.8 - Recovery and migration. Legacy New Tab and Explore routes resolve to the unified Explore view. Retain existing shortcut and background preferences. Do not delete underlying records when retiring New Tab widget customisation; preserve Dashboard settings and make supported widget types available there. Suggestions must not fabricate unavailable sources.

s3.B.b.iii.5 - Dashboard customisation. Dashboard is the sole Home widget surface. Customise exposes the widget picker, visibility, order, size, pin and lock controls, including supported former New Tab widget types. Locked widgets remain selectable while resisting movement. Dashboard layout saves independently of Explore background and shortcut preferences.

s3.B.b.iv.1 - Briefing. A dedicated New Tab destination for unread emails, AI messages, Connect updates and calendar events. It is separate from Dashboard's configurable widgets and Explore's search suggestions.

s3.B.b.iv.2 - Source ownership. Briefing references actual permitted records from their owning apps and opens the canonical item when selected. No duplicate inboxes or calendar records are created.

s3.B.b.iv.3 - Unread state. Show actual unread status where the source supports it; merely visiting Briefing does not mark all items read.

s3.B.b.iv.4 - Availability. Missing, disconnected or unavailable sources are clearly identified rather than represented as having no updates.

s3.B.b.iv.5 - Scope. Detailed Briefing layout, ordering and read/dismiss interactions remain to be specified.
