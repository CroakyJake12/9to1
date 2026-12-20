# Create and Work section ownership product declarations — verification

**Date:** 2026-12-20
**Request:** R-0016 (V10-REQ-00516, V10-REQ-00519), integrated with R-0007/R-0011

## Implemented

`CreateWorkSectionOwnershipService` (Haven.Desktop/Services) declares, with existing registered owners:

**Create `s4.C.e`** — product `product.create.frame`, `product.create.wave`, `product.create.motion`, `product.create.sculpt` → `F-INFO`; experience `experience.create.candidates` → `F-PLAT`; capability `capability.create.candidate` → `F-INFO`; authority `authority.create.output` → `F-TRUST`; competing capability `capability.create.existing` (existing `F-INFO`).

**Work `s4.C.f`** — product `product.work.write`, `product.work.present`, `product.work.boards`, `product.work.canvas`, `product.work.flow`, `product.work.decks`, `product.work.forms` → `F-INFO`; experience `experience.work.selected-content` → `F-PLAT`; capability `capability.work.content` → `F-INFO`; authority `authority.work.edit` → `F-TRUST`; competing capability `capability.work.existing` (existing `F-INFO`).

On product V10 runtime boot the service first verifies the R-0007 Build (`s4.C.c`) and R-0011 Organise (`s4.C.d`) audits exist and are valid on the same runtime, registers the existing capability owners in the canonical ownership registry and the other owners in the canonical SectionOwnership owner map, then audits Create and Work. Invalid declarations fail closed before the runtime is published to product services. Wired in `V10FoundationService.GetRuntimeAsync` after the Build and Organise declarations.

## Real product runtime verification

Source-built Release Haven on private Xvfb `:98`, fresh disposable profile `/tmp/opencode/haven-r0016-home` + `/tmp/opencode/haven-r0016-profile`. Onboarding → Continue locally; **Settings → Security & Privacy → Permissions** booted the real product V10 runtime and showed Device owner effective with the audit chain verified (`runtime-boot-permissions.png`).

Observed persisted `V10/platform.section-ownership.json` (copied alongside):

```text
s4.C.c valid=True section=Build    issues=0 registered=5  competing=['platform.app.register']      unreg=[] unregcomp=[]
s4.C.d valid=True section=Organise issues=0 registered=7  competing=['capability.organise.existing'] unreg=[] unregcomp=[]
s4.C.e valid=True section=Create   issues=0 registered=7  competing=['capability.create.existing']   unreg=[] unregcomp=[]
    [('product','product.create.frame','F-INFO'), ('product','product.create.wave','F-INFO'),
     ('product','product.create.motion','F-INFO'), ('product','product.create.sculpt','F-INFO'),
     ('experience','experience.create.candidates','F-PLAT'), ('capability','capability.create.candidate','F-INFO'),
     ('authority','authority.create.output','F-TRUST')]
s4.C.f valid=True section=Work     issues=0 registered=10 competing=['capability.work.existing']     unreg=[] unregcomp=[]
    [('product','product.work.write','F-INFO'), ('product','product.work.present','F-INFO'),
     ('product','product.work.boards','F-INFO'), ('product','product.work.canvas','F-INFO'),
     ('product','product.work.flow','F-INFO'), ('product','product.work.decks','F-INFO'),
     ('product','product.work.forms','F-INFO'), ('experience','experience.work.selected-content','F-PLAT'),
     ('capability','capability.work.content','F-INFO'), ('authority','authority.work.edit','F-TRUST')]
```

Each persisted audit has `valid: true`, `issues: []`, empty `unregisteredItems` and `unregisteredCompetingCapabilities`, and message “Section '…' names only registered owners and introduces no unregistered competing capability or authority.” Invalid/unauthorised and competing-capability invalidation rules are foundation-verified (`platform.create-section-ownership`, `platform.work-section-ownership`) and enforced by the same canonical audit.
