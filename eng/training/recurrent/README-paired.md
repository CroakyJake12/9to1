# Paired local Round 2 recurrence smoke audit

The owner-run benchmark's frozen 20-question suite is a diagnostic, not a
generalization or external frontier-model ranking. This independent tool verifies
the exact original 502-step anchor and input/response/identity digests, re-scores
local outputs with the pinned existing v1.2 scorer, and emits aggregate counts only.
It does not execute generated code, load a model, modify any runner, schedule jobs,
verify the hardware itself, or decide promotion. An identity supplied here must
come from actual verified execution receipts, not reconstructed claims.

Baseline audit (on the local PC; replace paths as appropriate):

```sh
python3 -B eng/training/recurrent/paired_smoke_audit.py \
  --suite "$SUITE" \
  --scorer-sha256 5e700b9a40d41fc20c8fb8d2c93ef57d86a20e89cd5517d55ec878aae4551178 \
  --baseline "$BASELINE" \
    31c1636214fbfca0be5e74067bbf8f307daac4840b386afa1dfaef19a5e43236 \
    f2f1955ec83d9ce4877e88163540662bb33deac9f8fcb67495f060f0a875fd4a
```

For candidate comparisons, add `--candidate DIRECTORY IDENTITY_SHA256
RESPONSES_SHA256 --candidate-loop ADAPTER_SHA256 DEPTH CONFIG_SHA256`. The
candidate run's actual `identity.json` must include `loop` with
`adapter_sha256`, integer `depth`, and `config_sha256`, all from the actual
pinned adapter/config and run. Keep the original Round2 checkpoint identity
separate. The config digest should bind placement, residual/contrast settings,
depth, and other effective recurrent options. The external caller owns custody
verification; the audit refuses an unpinned or mismatched declared identity and
cannot establish that an engine actually used the declared artifact.

Use the same research executable and full decode protocol for T1/T2/T3 control
arms where supported. A research path different from the earlier speculative
production baseline is explicitly non-matched. Full-suite common completion,
tokenization, settings, engine, declared environment and exact sidecar matches
are necessary but not sufficient for controlled comparison. Diagnostic paired
gains/losses and exact two-sided sign/McNemar p-value are not evidence of general
improvement on this hand-selected small suite. Wilson intervals are descriptive;
one question changes the full-suite score by five percentage points. Missing
items remain separate from wrong items. Throughput is descriptive, not
equal-compute or paired performance proof. Preserve both run receipts and
separate held-outs; do not tune against the answer key or promote on smoke alone.

The fixture test suite contains only synthetic test protocol strings (not
training or benchmark examples). The actual baseline was independently
re-scored on the owner PC. Private prompts, answers and model output remain
local; neither the fixture source nor the aggregate audit contains model output.
