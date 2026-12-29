# Command focus contrast: isolated source correction

Source base: frozen MC5 `42b6f50f6fbc14c2e8f503bd3bce9f0dc8ad021c`.
Actual pre-change visual evidence: Helium
`9911a744ff80b8c9dff488dc499424f207263b55`,
`/tmp/helium-r5-9911-shots-20261229/13-keyboard-focus.png`, the actual 1440px
saved Swarm roster and selected Lead/Roster controls. The two revisions share
the same CUI focus/state/theme files. Reviewed as rendered source evidence,
not a new launch or runtime verification of this increment.

## Observed problem and ownership

Sampled actual opaque selected fill `#023AB6` and dark adjacent surface
`#1B1C1C`. Lead edge `#2563EB` (the canonical focus token) and
Roster edge `#4D73C5`; relative luminance ratios:

| Pair | Contrast |
|---|---:|
| #2563EB vs #023AB6 | 1.779 |
| #4D73C5 vs #023AB6 | 2.003 |
| #2563EB vs #1B1C1C | 3.305 |
| #4D73C5 vs #1B1C1C | 3.720 |
| #FFFFFF vs #023AB6 | 9.197 |
| #FFFFFF vs #1B1C1C | 17.081 |
| #FFFFFF vs #2563EB | 5.169 |

Pixels establish the contrast problem, not which of both outlines was
the single native keyboard focus; Roster's edge may also be pointer hover
or ordinary border feedback. Native focused identity must be independently
observed in the post-change workflow.

- `CuiSurfacePaletteCatalog.Professional` derives palette Focus against
  the neutral *panel* (base line421), so it need not contrast against a
  selected accent control. `CuiThemeResourceApplier.ApplyProfessionalActions`
  (778–835) independently derives action fill and maps selected/navigation
  selection to the same solid primary brush. Helium's real
  `ChatSpace.cui` toggle-roster/roster-choice-lead declare
  Selected/SelectionRole=Navigation; they do not own independent focus
  painting. No Helium markup change.
- `CuiPropertyPresentation.Projection.RefreshFocusRing` blindly used
  CuiFocusBrush for its native FocusAdorner. `UpdateState` refreshed that
  ring *before* reconciling effective selected/pressed/disabled/foreground
  paint. The same shared theme focus token is also consumed by validation/
  compound controls, pointer hover outlines and Haven aliases; mutating
  it globally would change unrelated visuals.
- The maintained native Avalonia `Control.OnGotFocus` (383–414) builds and
  adds FocusAdorner **only** on actual Tab or Directional focus, and
  `OnLostFocus` (417–426) removes it. `AdornerLayer` (223–279) measures/
  arranges within the adorned target bounds and clips by default without
  changing the owner's layout. Neither native source nor input navigation
  methods are changed.
- Existing `CuiControlTemplates.Frame` binds the actual material frame to
  the owner and uses CuiHoverFeedback. CuiButtonFeedback may animate the
  frame's Background and transform; its representative gradient colour is
  decoration, **not** a contrast observation. We use the exact real frame
  or mark the fill unknown.

## Source-only implementation boundary

Affected implementation files:
- `framework/CUI/Runtime/CuiPropertyPresentation.cs`: existing original
  FocusAdorner template creates the contrast-aware adorner only for an
  ordinary command Button (excluding CheckBox, RadioButton, ToggleSwitch,
  RepeatButton, registered internal template parts and compound input).
  It retains the same CUI property store ownership and native focus
  gesture/lifecycle. Existing other adorners unchanged. Command ring
  refresh comes after semantic interaction state reconciliation; projection
  releases the adorner's observations on retirement.
- `framework/CUI/Runtime/CuiControlTemplates.cs`: one exact registration
  of the existing Button template's real `CuiMaterialBorder`. No new or
  alternate element tree in the button or input template.
- `framework/CUI/Runtime/CuiCommandFocusAdorner.cs`: rendering-only,
  noninteractive Border + inset Border. Only during actual adorner
  attachment it observes its owning button, explicitly registered frame,
  mutable solid brush instances and actual opacity/mask ancestors. Frame
  replacement rebinds observers; detachment, LostFocus removal and
  projection retirement remove subscriptions. Weak frame references avoid
  retaining an absent template. No arbitrary visual search or inferred
  nearest theme panel. No repeated focus calls or new hit area.

A fill is known only for the exact attached direct frame with equal bounds
and no offset/transform, actual fully opaque solid brush and opacity chain,
no hover/press overpaint and thin enough existing border/adequate dimensions.
Translucent, material, gradient, transition/overpaint, thick border, very
small or unprovable paint is treated as unknown. Actual current frame
background changes, owner foreground changes, in-place solid brush colour/
opacity mutations, ancestor opacity/mask and frame reattachment are
observed only while the adorner is mounted.

For known opaque fill, preserve the preferred theme focus ink if it
contrasts at least 3.2:1 (margin over 3:1), otherwise use the actual winning
solid foreground if it contrasts, or black/white with stronger contrast.
The exterior cannot generally be proven from a visual ancestor (overlap,
clip or material); no generic panel/brush guess. Add a narrow opposing
outer strip with >=3.2:1 mutual contrast to the dominant band, preserving
the theme focus ink where possible. For the sampled blue selection and
white foreground this derives a white dominant band (9.197:1 against the
fill) and existing blue outer band (5.169:1 against the dominant band;
sampled exterior 3.305:1). Unknown fill/exterior uses adjacent black/white
bands with mutual 21:1 contrast, not a claim that every unknowable exterior
pixel is itself contrasted. Actual rendering/sample checks remain needed.

Single dominant thickness from existing theme (2dp, high contrast 3dp);
known-fill outer companion 1dp, unknown dual fallback outer at most 2dp;
both scaled if needed to a total no more than one quarter of the smallest
target dimension. Inset inner corner radii by outer thickness. Existing
native target bounds/clip contain both bands: no negative margin, owner
layout, selection, action, input, pointer, hover/press, disabled, validation
or theme token mutation. Compound focus ownership/null adorner remains
unchanged. Genuine pointer-only focus still follows existing native/
interaction-state behavior; this path does not add a pointer adorner.

## Actual native acceptance plan (not executed yet)

Await parent-assigned guarded offline SDK slot. Do not run or add code-test
suites; compile result is distinct from actual UI. Launch exact built
candidate on fresh private profile/display, manifest/hash and actual route
receipt; no provider messages/setup, live profile or owner display.

1. Keyboard Tab/Shift+Tab (and genuine directional navigation where
   supported) into actual Study Back/Refresh and Team/Swarm ordinary
   selected Lead, Roster, mode buttons and primary Save. Use synthetic
   local assistants/roster only, no model sends. Observe actual keyboard
   focused identity through owner-scoped native accessibility state on the
   private DBus/display if available (AT-SPI bindings present, no query yet);
   otherwise do not claim a focused identity solely from two similar
   outlines. Observe actual keyboard focus moves and native LostFocus/
   removal when tabbing away or closing. Capture the same control unfocused
   and focused; sample actual interior fill, dominant band, companion and
   adjacent exterior pixels, record contrast and identify any failure.
2. Verify actual pointer hover/pointer click (no new keyboard adorner),
   pressed state, selection remains visually separate, disabled control
   skipped, ordinary neutral/primary and Manager Create/Save; validation
   remains distinct and existing compound composer input has its own outer
   focus, no duplicate ring. Confirm theme switch and selection/hover
   transition while focused, geometry/hit target does not shift. Check
   actual tiny and rounded controls, clipping at 1440/1280/720 and keyboard
   tab order. No unrelated layout changes.
3. Actual representative dark/light appearances and approved themes:
   Professional, Glow, Bubble, Retro, Playful/Expressive, Comic/Cinematic,
   FrostedGlass, Metallic, Western; dark/light high contrast, user custom
   solid/gradient/material where actually available. Switch theme while
   focused, repeat Tab/Shift+Tab/hover. Prefer existing semantic focus ink
   on known contrast and verify the two-tone unknown fallback remains
   legible, no clipped text or layout change. Sample both inner and exterior
   adjacent colours; record unknown-gradient limits, do not fabricate
   universal contrast or claim untested appearance variants. Use native
   actual screenshot evidence and scoped accessibility proof; record
   remaining limitations/ratings rather than blanket theme acceptance.

At this checkpoint only source inspection, comparison of existing actual
rendered pixels, relative luminance arithmetic and git diff check are
complete. **Not compiled, not launched, not accepted.** No SDK/main/Astra
or Helium branch, shared token or live-provider changes.
