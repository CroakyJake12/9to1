# 9to1 V10.1 — Implementation workstream

This directory is the persistent requirement-level implementation and verification register for V10.1 parity. It is generated from the V10.1 review-candidate deliverables and updated from real runtime verification evidence.

## Current checkpoint

- **Branch:** `v10.1-shared-foundations`
- **Foundation runtime:** `9to1 Workspace/shared/src/NineToOne.V10/` (Contracts, Support, Trust, Platform, Information, Interface, Intelligence, Development, Host)
- **Architecture:** CONTRACT-CORE has no project references; each foundation references only CONTRACT-CORE and the shared persistence/crypto Support library; no foundation imports another foundation; `Host` is the only composition root. Check: `docs/development/v10.1/evidence/architecture-check.json`.
- **Runtime verification:** 17/17 workflows passed against the built `v10` CLI, including a second runtime instance over the same data directory for Thread/job/workspace persistence. Report: `docs/development/v10.1/evidence/runtime-verification.json` and `.txt`.
- **Register:** `V10.1-IMPLEMENTATION-REGISTER.json` / `.md`; **remaining work:** `V10.1-REMAINING-WORK.md`.

No product parity is claimed. Requirements recorded as `FOUNDATION_RUNTIME_VERIFIED_PRODUCT_INTEGRATION_PENDING` have passed a foundation runtime contract workflow; they are not yet integrated into the shipped product UX, Atlas interaction or the requirement's complete acceptance contract. All other requirements remain `NOT_STARTED`; work packages blocked by recorded owner decisions are `BLOCKED_OWNER_DECISION`.

## Commands

```sh
export PATH="$HOME/.dotnet:$PATH"
dotnet build "9to1 Workspace/shared/src/NineToOne.V10/Host/NineToOne.V10.Host.csproj"
dotnet run --project "9to1 Workspace/shared/src/NineToOne.V10/Host/NineToOne.V10.Host.csproj" -- verify \
  --json docs/development/v10.1/evidence/runtime-verification.json | tee docs/development/v10.1/evidence/runtime-verification.txt
python3 tools/v10.1/architecture_check.py > docs/development/v10.1/evidence/architecture-check.json
python3 tools/v10.1/build_register.py
```

Owner profile bootstrap for ordinary use requires `V10_OWNER_PASSWORD` and writes the recovery key only to an owner-readable file in the selected data directory:

```sh
V10_OWNER_PASSWORD='…' dotnet run --project "9to1 Workspace/shared/src/NineToOne.V10/Host/NineToOne.V10.Host.csproj" -- bootstrap --data /path/to/v10-data
```

## Evidence mapping

`evidence.json` maps each passing runtime check to the requirement IDs it directly exercises. `tools/v10.1/build_register.py` combines that mapping, the passing report and the architecture check with the V10.1 specification register (all 2,978 requirements and 280 work packages) to produce the persistent register. Regenerating the register never upgrades a requirement to product-parity complete.
