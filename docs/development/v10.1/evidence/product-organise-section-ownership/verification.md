# Organise section ownership product declaration — verification

**Date:** 2026-12-20
**Request:** R-0011 (V10-REQ-00512), integrated with R-0007/C-0007

## Implemented

`OrganiseSectionOwnershipService` (Haven.Desktop/Services) declares section `s4.C.d` **Organise** with existing registered owners:

- product `product.organise.files` → `F-INFO`
- product `product.organise.connect` → `F-INFO`
- product `product.organise.planner` → `F-INFO`
- product `product.organise.automations` → `F-INFO`
- experience `experience.organise.task-activity` → `F-PLAT`
- capability `capability.organise.items` → `F-INFO`
- authority `authority.organise.effects` → `F-TRUST`
- competing capability `capability.organise.existing` (existing owner `F-INFO`)

On product V10 runtime boot it first verifies the R-0007 Build declaration `s4.C.c` exists and is valid on the same runtime, then registers the existing capability owners in the canonical ownership registry, registers the product/experience/authority owners in the canonical SectionOwnership owner map, audits `s4.C.d` and only publishes the runtime if the audit is valid. Wired in `V10FoundationService.GetRuntimeAsync`.

## Real product runtime verification

Launched the source-built Release Haven on private Xvfb `:98` with fresh disposable profile `/tmp/opencode/haven-r0016-home` + `/tmp/opencode/haven-r0016-profile`. Continued locally (onboarding completed), opened **Settings → Security & Privacy → Permissions** in the real app, which booted the product V10 runtime. The real Permissions page showed Device owner effective with the audit chain verified (`runtime-boot-permissions.png`).

Persisted canonical file `V10/platform.section-ownership.json` (copied alongside) contains:

```text
s4.C.c valid=True section=Build issues=0 registered=5 competing=['platform.app.register'] unreg=[] unregcomp=[]
s4.C.d valid=True section=Organise issues=0 registered=7 competing=['capability.organise.existing'] unreg=[] unregcomp=[]
    [('product','product.organise.files','F-INFO'), ('product','product.organise.connect','F-INFO'),
     ('product','product.organise.planner','F-INFO'), ('product','product.organise.automations','F-INFO'),
     ('experience','experience.organise.task-activity','F-PLAT'), ('capability','capability.organise.items','F-INFO'),
     ('authority','authority.organise.effects','F-TRUST')]
```

Observed JSON: `"valid": true`, `"issues": []`, empty `unregisteredItems` / `unregisteredCompetingCapabilities`, `"message": "Section 'Organise' names only registered owners and introduces no unregistered competing capability or authority."`

Negative/unauthorised audit and competing-capability invalidation are foundation-verified in `platform.organise-section-ownership`; this product declaration uses the same canonical service and audits on every fresh runtime boot.
