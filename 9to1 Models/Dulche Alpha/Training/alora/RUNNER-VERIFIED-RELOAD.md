# Supervised ALORA CPU runner: verified reload (opt-in)
The production CPU recipe supports an optional `settings.verified_reload`
object containing exactly `trusted_local` (boolean) and `receipts` (mapping of
admitted shard basename to independently approved {path,sha256} input).
Omit it to retain legacy behavior. An explicit empty mapping with
trusted_local false performs guarded full verification; trusted_local true
can produce a local receipt for later approved reuse. The preparer copies
and pins receipts with the existing workflow inputs; output never grants
itself authority. Old deployments and checkpoint identity remain unchanged.
The runner checks the existing job control and live admitted RAM/checkpoint
disk reserve while verifying the same open descriptor. Existing supervisor
admission, startup timeout, cgroup and isolation remain authoritative.
The run identity/result includes per-shard mode, actual bytes hashed,
duration and immutable receipt pins. A fresh full-hash claim is true only
when every shard was newly hashed. The output manifest is exclusive and
requires independent approval before any subsequent reuse.
A changed file, mount/boot, or missing trusted proof still hashes; wrong
bytes fail. A changed input pin fails workflow validation. This is CPU
runner wiring, not a GPU execution permission, speed claim, or automatic
production activation. A real supervised startup under its Landlock and
resource guards, and full-size model timing/identity checks, remain
required before release enablement. Do not use this to start new training.
