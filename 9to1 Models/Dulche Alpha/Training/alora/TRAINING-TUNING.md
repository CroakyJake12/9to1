# Train: persisted tuning observations (schema 1)

The training_tuning module stores canonical immutable observation records by
SHA-256. Identity includes base, adapter, tokenizer, runtime, driver, physical
device, training contract and workload digests. Driver/device strings are exact
identities; use actual hardware UUIDs, not an ordinal. Any change invalidates
selection. Records are written with atomic no-overwrite publication and fsync.
The trusted control owner must separately pin both the record and physically
qualified receipts; a hash alone is not proof of numerical parity or safety.

The selector ranks verified same-workload observations by supervised tokens per
measured wall second. It accepts only settings that still fit live per-device
cache allowance and permitted prefetch depth and whose kernel implementations
remain supported. It returns None for conservative reference fallback when
identity, evidence, capacity, or capability is missing. It does not grant
admission or extrapolate settings, alter optimizer snapshots, or override a
watchdog. W1's device_budget cache allowance is the live authority. Record
location must be owner-controlled. POSIX file operations target the Ubuntu
training host. No implicit tuning trials or background GPU allocations.

CPU schema/persistence/selection qualification only. Runner binding, trusted
receipt registry, automatic actual observation collection, kernel/transfer
capabilities, GPU numerical/gradient parity, same-workload timing and hardware
migration acceptance remain pending. No setting is activated by this commit.
