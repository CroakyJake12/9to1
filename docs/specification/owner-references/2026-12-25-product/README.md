# 9to1 V10.1 product decisions

These are scoped owner amendments for local development, agreed on 25 December 2026. They take precedence over the earlier wording for the items below. They do not promote unrelated review-candidate clauses or establish implementation or release acceptance. Keep unresolved decisions and test results in the development record.

## Design authority and shared controls

The owner withdrew the supplied Atlas on 25 December because it is corrupted. Discard it as a design, implementation and acceptance reference. Retain historical files for provenance. Use current product decisions, the functional specification, the shared component architecture, the specified design references and the results of real interactions. The Files donor exception remains in place.

**Present · V10-REQ-02439 and V10-REQ-01798 to 01804.** Consolidate the document header, menu and editing rows into one split omnibar immediately below the Haven address bar. Give each section its own pill. Group the document menu, title, undo and redo on the left. Use the middle for insertion and tools that apply to the current selection. Group save status, Properties and Present on the right. Keep less-used commands accessible through grouped menus. Avoid overlays that obscure text or displace the slide as the selection changes. Notes start collapsed and can be opened without losing selection. Restore a user's saved preference.

**Floating AI.** Centre the floating AI bar horizontally in the available workspace, accounting for visible side panels and keeping notes, zoom and editing controls accessible. Its position follows the available workspace as panels open and close.

## Finding information and asking a question

**V10-REQ-02261 to 02264 · Haven address row.** Offer Explore, Web, Files and Ask in that order. The user can change mode without sending, navigating, attaching content or losing what they typed. Ctrl+L focuses the editable address. Alt+1 through Alt+4 select the corresponding mode. Escape dismisses an offered suggestion before cancelling an edit.

Recognise an explicit http:// or https:// prefix while the user edits the address and switch to Web immediately. Wait for submission to navigate. For a likely web destination such as example.com in Files, show a quiet, actionable Tab hint. Leave ambiguous text in the chosen mode and preserve normal focus traversal when there is no hint. Make these decisions locally and deterministically, without sending typed text to search, DNS or a model.

Enter in Ask sends the typed question to a new Spaces conversation. In an application tab, include that tab as a visible, removable reference by default, even when the wording is ambiguous. For example, a user asking about a presentation can see the Present reference before sending. In the absence of an app context, a general question carries no page by default. Offer @ references to permitted files, tabs, actions and connectors. Keep the user's removals through further typing. Resolve the referenced resource with its owner and recheck access at use. A reference alone never authorises an action. Do not silently include other tabs, groups, downloads or the whole workspace. Preserve a recoverable draft and explain any failure to open or send. Do not silently choose a provider or resubmit on reopening.

**EXP-BROWSE · first use.** Ask the user which browser engine should be the default on first use. Show the real availability of Firefox and Chromium. Preserve explicit tab choices, site preferences and saved defaults, in that order. If an engine is unavailable, retain the destination and offer explicit recovery. Never silently route to another engine. Both engines remain core scope.

## Theme and font settings

**V10-REQ-00156 to 00165 and UI-02 · shared UI.** Show all nine built-ins at equal prominence. In the existing picker order these are Professional, Glow, Expressive, Frosted Glass, Bubble, Metallic, Retro, Western and Comic. Keep Create theme available. Expressive replaces Playful at its existing persisted identity. Continue reading legacy selections without losing personalised settings. Keep authored content, current selection, layout, open documents and undo history intact when switching.

All applications consume the shared 9UI implementation, including the existing CUI runtime. Themes control shape, type hierarchy, spacing, motion, surfaces, elevation and interaction feedback. Honour accessibility preferences, explicit font choices, reduced motion and high contrast across themes.

- Expressive follows the official Material 3 Expressive components and motion system, with subtle environmental lighting on readable surfaces.
- Professional follows Unsloth Studio with a more visible accent and substantially less environmental influence than Expressive. Aim for restrained movement and clean surfaces.
- Glow keeps its accent-derived continuous gradient, raised filtered panels, fluid control transitions and animated hover rims. The user can customise or disable background animation. Turning it off retains the same static field.
- Retro follows OpenCode and T3 Code with defined regions, precise alignment, restrained motion and sharper corners. Retire the old-display styling direction. Avoid CRT effects, scanlines and pixel fonts.

Resolve one background field for each window. Use cached accent and wallpaper colours for Expressive and Professional, with limited in-app filtering for raised surfaces. Do not capture the screen. Keep foreground text and controls crisp. Provide opaque, readable high-contrast surfaces.

**Fonts.** Settings has one Fonts destination, also reachable from Personalisation beside accent colour. People can set the heading, body and code families independently and add fonts to one shared catalogue available in Write, Present, Games, CUI and other applications. The catalogue lists installed fonts and files the user has added locally to 9to1. Adding a file does not install a system font or upload it. All themes default to Montserrat for headings and body, with a shared monospace code family. Explicit choices persist across theme changes and restarts. Changing interface fonts does not rewrite authored content.

## Shared workflow behaviour

Group related profile actions and disclose advanced tools progressively. The profile Resource monitor expands in place and uses measured runtime data (V10-REQ-02668). Keep Task activity separate. Balance the shared composer at narrow and wide widths and reduce attachment-menu bounce. Show progress only for observed work and preserve cancellation and recovery. Measure delays at the source.

Direct human actions such as editing and drawing do not require AI approvals. Keep the canonical permission check at execution. Identify genuine user intent through a trusted action path. Keep AI actions bound to their authorised principal, scope and lifetime across delegation, retries and app transitions.

Use permission-checked resource references, shared events, registered actions, durable work, provenance and inspectable receipts for cross-application work. Preserve context and allow users to recover interruptions without repeating effects. The discussion-to-game example is illustrative and does not define a special integration.

## Source record

The starting document is the 18 December V10.1 Platform Specification, SHA-256 `c4d75635d84f2d5fc3ad54ff5eb27a9f6d91aa393ee569255086702fa87d6a9d`. The December 20 ordering and Files donor exception remain in effect. The December 25 decisions come from the three owner briefs and the replies on picker visibility, window lighting, Fonts, Ask and browser engine selection. Review and acceptance evidence belongs separately in the workstream register.
