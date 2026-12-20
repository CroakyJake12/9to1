# Owner direction — V10.1 prioritisation and engineering decisions (2026-12-20)

This is a prioritisation adjustment, not a restart or change of responsibilities.

## Owner decisions

- Use the latest available **Unreal Engine 6** development revision.
- **Commercial licensing and distribution decisions are deferred** and must not prevent permitted engineering work.
- **Freefall already has an existing implementation.** Locate, inspect, verify and integrate it through its canonical interfaces. Do not unnecessarily rebuild it and do not treat its source revision as an owner-blocked decision.
- Resolve routine engineering decisions autonomously using the V10.1 Specification, authoritative V10.1 Atlas and existing source.

## Implementation order

1. Shared foundations and canonical services.
2. **Home, Spaces, Files, conversations and Settings.**
3. **Build, Games, Automations and developer tooling.**
4. **Write, Data, Present, Canvas and Boards.**
5. Pictures, Motion, Wave and remaining secondary applications.

Prioritise genuinely usable, polished, end-to-end experiences in higher-priority applications. The foundations worker prioritises shared capabilities that unblock the highest-priority applications; the product worker consumes those capabilities and continues independent work while dependencies are outstanding.

Maintain the existing coordination register, ownership boundaries, runtime verification and visual acceptance procedures. Do not reduce quality, introduce temporary duplicated foundations, abandon existing work or remove lower-priority applications from the specification. The objective is to make 9to1 practically useful as early as possible while progressing towards complete V10.1 parity.
