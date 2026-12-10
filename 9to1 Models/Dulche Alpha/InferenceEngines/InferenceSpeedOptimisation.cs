namespace Dulche.Runtime;

/// <summary>One measured candidate configuration for Optimise Speeds (s13.C.10). A candidate is
/// comparable only when it names the SAME model, artifact, hardware, context and quantisation as
/// the baseline: Optimise Speeds may tune engine/slots/speculation, never weights, quantisation
/// quality or requested context. Speculative decoding is eligible only with exact verification
/// (draft tokens are verified, never counted as delivered output).</summary>
public sealed record SpeedOptimisationCandidate(
    string ConfigurationId,
    InferenceEngine Engine,
    int Slots,
    bool SpeculativeEnabled,
    bool SpeculativeExactVerification,
    ModelIdentity Model,
    string ArtifactFingerprint,
    string HardwareFingerprint,
    string RuntimeFingerprint,
    long ContextTokens,
    string Quantization,
    double WorstAcceptedTokensPerSecond,
    int Observations,
    bool QualityChecksPassed,
    bool ErrorFreeRuns);

/// <summary>Outcome of an Optimise Speeds selection. The baseline is always retained in
/// <see cref="RollbackConfiguration"/>; applying a candidate never destroys the prior confirmed
/// configuration, and a candidate that does not beat the baseline's worst measured rate keeps the
/// baseline (stable configuration over unverified novelty).</summary>
public sealed record SpeedOptimisationResult(
    SpeedOptimisationCandidate Selected,
    SpeedOptimisationCandidate Baseline,
    bool Changed,
    string Reason,
    IReadOnlyList<string> RejectedConfigurationIds)
{
    /// <summary>Always the prior confirmed baseline: rollback never depends on the selection.</summary>
    public SpeedOptimisationCandidate RollbackConfiguration => Baseline;
}

/// <summary>Pure selection logic for s13.C.10: benchmark under comparable workloads, test stability
/// (worst accepted-token rate across observations, quality checks passed, error-free runs), then
/// automatically apply the fastest validated stable configuration within the authorised slot cap.
/// Measurement itself stays with the canonical calibration/benchmark owners; this type never
/// invents a measurement.</summary>
public static class InferenceSpeedOptimiser
{
    public static SpeedOptimisationResult Select(
        SpeedOptimisationCandidate baseline,
        IReadOnlyList<SpeedOptimisationCandidate> candidates,
        int admittedSlotCap)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(candidates);
        if (admittedSlotCap < 1) throw new ArgumentOutOfRangeException(nameof(admittedSlotCap));

        var rejected = new List<string>();
        SpeedOptimisationCandidate? best = null;
        foreach (var candidate in candidates)
        {
            if (candidate.ConfigurationId == baseline.ConfigurationId) continue;
            if (!Comparable(baseline, candidate, admittedSlotCap, out var reason))
            {
                rejected.Add(candidate.ConfigurationId + " (" + reason + ")");
                continue;
            }
            var better = best is null
                || candidate.WorstAcceptedTokensPerSecond > best.WorstAcceptedTokensPerSecond;
            if (better) best = candidate;
        }

        if (best is not null && best.WorstAcceptedTokensPerSecond > baseline.WorstAcceptedTokensPerSecond)
        {
            return new(best, baseline, true,
                $"Optimise Speeds selected '{best.ConfigurationId}' ({best.Engine}, {best.Slots} slot(s), speculative={best.SpeculativeEnabled}): worst accepted rate {best.WorstAcceptedTokensPerSecond:0.##} tok/s over {best.Observations} observation(s) beats baseline '{baseline.ConfigurationId}' at {baseline.WorstAcceptedTokensPerSecond:0.##} tok/s. Same model/artifact/hardware/context/quantisation; quality checks passed; speculative output exactly verified where enabled. Baseline retained for rollback.",
                rejected);
        }
        return new(baseline, baseline, false,
            best is null
                ? "No candidate was comparable and validated under the same model/artifact/hardware/context/quantisation with quality checks passed and exactly-verified speculation; baseline retained."
                : $"Fastest validated candidate '{best.ConfigurationId}' ({best.WorstAcceptedTokensPerSecond:0.##} tok/s worst accepted) does not beat the baseline '{baseline.ConfigurationId}' ({baseline.WorstAcceptedTokensPerSecond:0.##} tok/s); baseline retained for stability.",
            rejected);
    }

    private static bool Comparable(SpeedOptimisationCandidate baseline, SpeedOptimisationCandidate candidate,
        int admittedSlotCap, out string reason)
    {
        if (candidate.Model != baseline.Model) { reason = "different model"; return false; }
        if (candidate.ArtifactFingerprint != baseline.ArtifactFingerprint) { reason = "different artifact"; return false; }
        if (candidate.HardwareFingerprint != baseline.HardwareFingerprint) { reason = "different hardware"; return false; }
        if (candidate.ContextTokens != baseline.ContextTokens) { reason = "changes requested context"; return false; }
        if (!string.Equals(candidate.Quantization, baseline.Quantization, StringComparison.Ordinal)) { reason = "changes quantisation quality"; return false; }
        if (candidate.Slots < 1 || candidate.Slots > admittedSlotCap) { reason = $"slots {candidate.Slots} outside admitted cap {admittedSlotCap}"; return false; }
        if (candidate.SpeculativeEnabled && !candidate.SpeculativeExactVerification) { reason = "speculative decoding without exact verification"; return false; }
        if (!candidate.QualityChecksPassed) { reason = "quality checks did not all pass"; return false; }
        if (!candidate.ErrorFreeRuns) { reason = "runs were not error-free (stability)"; return false; }
        if (candidate.Observations < 1 || !double.IsFinite(candidate.WorstAcceptedTokensPerSecond) || candidate.WorstAcceptedTokensPerSecond <= 0)
        { reason = "no finite measured accepted-token rate"; return false; }
        reason = "";
        return true;
    }
}
