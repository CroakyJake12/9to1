using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HavenOS.Apps.Dev.Autonomous;

/// <summary>
/// Pure, deterministic loop detection for the native autonomous runtime.
/// It extends the existing no-progress supervisor: the engine feeds it one
/// bounded evidence entry per worker turn and acts on its assessment through
/// the existing interrupt / confirmed-stop / context-epoch / blocked-task
/// boundaries. Progress is a fingerprint of retained state (exact source diff,
/// fresh verification bound to that diff, milestone advancement), so repeated
/// operations after genuine progress are productive, while semantic repeats,
/// identical failures, reasoning repeats, no-progress cycles and oscillating
/// reversals without a fingerprint change are loops. Transient deferrals
/// (SDK admission, resource guards, timeouts) are excluded from evidence and
/// wall-clock duration is never used, so long builds/inference cannot trip it.
/// </summary>
public static class DeveloperLoopDetector
{
    public sealed record Assessment(
        DeveloperLoopKind Kind,
        int NoProgressStreak,
        IReadOnlyList<int> EvidenceTurns,
        IReadOnlyList<string> AttemptedStrategyKeys,
        int OscillationReturns);

    public static bool CanRenewContext(DeveloperAutonomousMission mission, bool completionActive)
    {
        ArgumentNullException.ThrowIfNull(mission);
        return !completionActive && !mission.CompletionStopUnconfirmed && mission.ActiveDulcheRunId is null;
    }

    public static string ComputeProgressFingerprint(DeveloperMissionTask task)
    {
        ArgumentNullException.ThrowIfNull(task);
        var verification = task.Verification is { } report
            && string.Equals(report.SourceDiffSha256, task.DiffSha256, StringComparison.Ordinal)
            && !IsTransientVerification(report)
            ? $"{report.BuildProject}|{report.TestProject}|{report.TestFilter}|{report.BuildExitCode}|{report.TestExitCode}|{report.TestsPassed}|{report.TestsFailed}|{report.TestsSkipped}|{(report.BuildSucceeded ? 1 : 0)}|{(report.TestsSucceeded ? 1 : 0)}"
            : "none";
        var review = task.Review is { } r
            ? $"{r.DiffSha256}|{(r.Approved ? 1 : 0)}|{Hash(NormalizeWords(r.Reason))}"
            : "none";
        var integration = task.Integration?.CommitRevision ?? "none";
        var changed = string.Join(",", task.ChangedPaths.Order(StringComparer.Ordinal));
        return DeveloperAutonomousMissionStore.Sha256Hex(
            $"{task.DiffSha256}|{changed}|{verification}|{task.State}|{review}|{integration}");
    }

    /// <summary>
    /// State-derived remaining-steps guidance for worker receipts, loop
    /// interrupts and context renewals. Pure and deterministic: the exact
    /// retained diff, whether a focused test file already changed, and
    /// whether passing verification is bound to that exact diff decide the
    /// ordered steps, so a worker that already edited is told to test and
    /// complete instead of exploring again.
    /// </summary>
    public static string RemainingStepsGuidance(
        IReadOnlyList<string> changedPaths,
        string? diffSha256,
        bool hasFreshVerification,
        bool hasTestChange)
    {
        ArgumentNullException.ThrowIfNull(changedPaths);
        var diff12 = string.IsNullOrEmpty(diffSha256)
            ? "none"
            : diffSha256[..Math.Min(12, diffSha256.Length)];
        if (changedPaths.Count == 0)
            return "Remaining required steps: make the smallest verifiable edit_file that advances the acceptance criteria "
                + "(exploration alone does not count as progress), then add or update a focused test file, "
                + "run_tests on the exact diff, and complete_task only after verification passes on that diff.";
        if (hasFreshVerification)
            return $"Remaining required step: diff {diff12} already has passing verification on this exact diff; "
                + "call complete_task now, do not continue reading files or re-editing unless a receipt names a concrete defect.";
        var testStep = hasTestChange
            ? "a test file already changed for this diff; do not add more tests unless verification shows a concrete gap"
            : "edit or create a focused test file covering the acceptance criteria";
        return $"Remaining required steps for diff {diff12} across {changedPaths.Count} changed file(s) ({string.Join(", ", changedPaths)}): "
            + $"1) {testStep}; 2) run_tests with project, test_project and test_filter on this exact diff; "
            + "3) complete_task only after verification passes on that exact diff. "
            + "Exploratory reads and searches do not advance verification; read more source only if a receipt names a concrete defect or blocker.";
    }

    public static bool IsTransientVerification(DeveloperBuildVerificationReport report) =>
        report.BuildExitCode == 124 || report.TestExitCode == 124
        || report.CombinedOutput.Contains("[MEM GUARD]", StringComparison.OrdinalIgnoreCase)
        || report.CombinedOutput.Contains("[DISK GUARD]", StringComparison.OrdinalIgnoreCase)
        || report.CombinedOutput.Contains("[TIME GUARD]", StringComparison.OrdinalIgnoreCase)
        || report.CombinedOutput.Contains("[SDK SCHEDULER] Deferred", StringComparison.OrdinalIgnoreCase);

    public static bool IsSdkLaneDeferral(DeveloperBuildVerificationReport report) =>
        report.CombinedOutput.Contains("[SDK SCHEDULER] Deferred", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Semantically normalizes a worker action before hashing: same-page
    /// range and query variants of the same read or search collide (reads of
    /// different 200-line pages do not), edit payloads stay exact,
    /// verification scope ignores the test_filter/filter alias, and the
    /// optional memory note never disguises a repeat.
    /// </summary>
    public static string SemanticKeyMaterial(string op, JsonObject? action)
    {
        static string Text(JsonObject? a, params string[] names)
        {
            if (a is null) return "";
            foreach (var name in names)
                if (a[name]?.ToString() is { } v && !string.IsNullOrWhiteSpace(v)) return v;
            return "";
        }
        static string NormPath(string path) =>
            path.Trim().Replace('\\', '/').TrimStart('.', '/').ToLowerInvariant();
        static string NormWords(string text) =>
            Regex.Replace(text.ToLowerInvariant(), @"\s+", " ").Trim();
        // Reads collapse only within the same 200-line page: re-reading one
        // region at shifted offsets is a repeat, but paging through different
        // sections of a large file is legitimate staged exploration.
        static int ReadPage(JsonObject? a)
        {
            var start = 1;
            if (a is not null && a["start"] is not null
                && int.TryParse(a["start"]!.ToString(), out var parsed))
                start = parsed;
            return Math.Max(0, (start - 1) / 200);
        }

        var material = op switch
        {
            "read_file" => $"{op}|{NormPath(Text(action, "path", "file"))}|p{ReadPage(action)}",
            "list_files" => $"{op}|{NormPath(Text(action, "path", "file"))}",
            "search_files" => $"{op}|{NormWords(Text(action, "query", "text"))}|{NormPath(Text(action, "path"))}",
            "recall" => action is not null && action["index"] is not null
                ? $"recall|index|{Text(action, "index")}"
                : $"recall|query|{NormWords(Text(action, "query"))}",
            "edit_file" => EditMaterial(action),
            "create_file" => $"create_file|{NormPath(Text(action, "path"))}|{Hash(Text(action, "content"))}",
            "run_build" or "run_tests" =>
                $"{op}|{NormPath(Text(action, "project", "build_project"))}|{NormPath(Text(action, "test_project"))}|{NormWords(Text(action, "test_filter", "filter"))}",
            "delegate" => $"delegate|{NormWords(Text(action, "objective"))[..Math.Min(500, NormWords(Text(action, "objective")).Length)]}",
            "complete_task" => $"complete_task|{NormWords(Text(action, "summary"))[..Math.Min(300, NormWords(Text(action, "summary")).Length)]}",
            "defer_task" or "block_task" => $"{op}|{NormWords(Text(action, "reason"))[..Math.Min(300, NormWords(Text(action, "reason")).Length)]}",
            "programme_read" => $"programme_read|{Text(action, "id").Trim()}",
            "programme_list" => $"programme_list|{Text(action, "module").Trim()}",
            "git_diff" => "git_diff",
            "compact" => "compact",
            _ => op,
        };
        return material.Length > 4096 ? material[..4096] : material;
    }

    private static string EditMaterial(JsonObject? action)
    {
        if (action is null) return "edit_file";
        var parts = new List<string>();
        if (action["edits"] is JsonArray edits)
        {
            foreach (var item in edits.OfType<JsonObject>())
                parts.Add($"{item["path"]?.ToString() ?? ""}:{Hash(item["old"]?.ToString() ?? "")}->{Hash(item["new"]?.ToString() ?? "")}");
        }
        else
        {
            parts.Add($"{action["path"]?.ToString() ?? ""}:{Hash(action["old"]?.ToString() ?? "")}->{Hash(action["new"]?.ToString() ?? "")}");
        }
        parts.Sort(StringComparer.Ordinal);
        return "edit_file|" + string.Join(";", parts);
    }

    public static string ReasoningFingerprint(string? reasoning)
    {
        if (string.IsNullOrWhiteSpace(reasoning)) return "";
        return Hash(NormalizeWordsDigits(reasoning));
    }

    public static string DiagnosticFingerprint(string? receipt, DeveloperBuildVerificationReport? report)
    {
        if (report is not null)
        {
            var diags = report.Diagnostics
                .Select(d => $"{d.RelativePath}:{d.Line}:{d.Column}:{d.Severity}:{d.Code}")
                .Order(StringComparer.Ordinal);
            return Hash($"{report.BuildProject}|{report.TestProject}|{report.TestFilter}|{report.BuildExitCode}|{report.TestExitCode}|{report.TestsPassed}|{report.TestsFailed}|{string.Join(";", diags.Take(30))}");
        }
        if (string.IsNullOrWhiteSpace(receipt)) return "";
        var first = receipt.Split('\n', 2)[0];
        return Hash(NormalizeWordsDigits(first));
    }

    public static Assessment? Assess(
        IReadOnlyList<DeveloperLoopTurnEvidence> evidence,
        IReadOnlyList<string> progressHistory,
        int noProgressThreshold,
        int repeatedActionThreshold,
        int oscillationReturnThreshold)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(progressHistory);
        if (evidence.Count == 0) return null;

        // Transient deferrals never count as loop evidence (defensive: the
        // engine does not append them, but a retained window must stay safe).
        var usable = evidence.Where(e => e.ResultClass != DeveloperLoopResultClass.TransientDeferred).ToArray();
        if (usable.Length == 0) return null;
        var current = usable[^1];

        // Trailing run with an unchanged progress fingerprint = turns since
        // the last genuine progress (diff / fresh verification / milestone).
        var streak = 0;
        for (var i = usable.Length - 1; i >= 0 && usable[i].ProgressSha256 == current.ProgressSha256; i--)
            streak++;
        var trailing = usable[(usable.Length - streak)..];
        var attempted = trailing.Select(e => e.SemanticKeySha256[..Math.Min(12, e.SemanticKeySha256.Length)])
            .Distinct(StringComparer.Ordinal).Take(12).ToArray();

        static Assessment Make(DeveloperLoopKind kind, DeveloperLoopTurnEvidence[] hits, int streakValue, string[] keys, int returns = 0) =>
            new(kind, streakValue, hits.Select(h => h.TurnCount).ToArray(), keys, returns);

        // 1) Identical failed tool: same semantic action + same diagnostic, failing.
        var failedGroups = trailing
            .Where(e => e.ResultClass is DeveloperLoopResultClass.Failed or DeveloperLoopResultClass.Rejected
                or DeveloperLoopResultClass.VerificationFailed)
            .GroupBy(e => (e.SemanticKeySha256, e.DiagnosticSha256));
        foreach (var group in failedGroups)
            if (group.Count() >= repeatedActionThreshold)
                return Make(DeveloperLoopKind.RepeatedFailedTool, group.ToArray(), streak, attempted);

        // 2) Repeated reasoning with no progress (different actions allowed).
        foreach (var group in trailing.Where(e => e.ReasoningSha256.Length > 0).GroupBy(e => e.ReasoningSha256))
            if (group.Count() >= repeatedActionThreshold)
                return Make(DeveloperLoopKind.RepeatedReasoning, group.ToArray(), streak, attempted);

        // 3) Repeated semantically equivalent action with no progress.
        foreach (var group in trailing.GroupBy(e => e.SemanticKeySha256))
            if (group.Count() >= repeatedActionThreshold)
                return Make(DeveloperLoopKind.RepeatedSemanticAction, group.ToArray(), streak, attempted);

        // 4) Oscillating reversals: current progress fingerprint returned to
        // a previously held value more than once (A->B->A->B->A ...). A single
        // revert is ordinary correction and does not fire at the default.
        var returns = 0;
        if (progressHistory.Count > 1)
        {
            var priorOccurrences = 0;
            for (var i = 0; i < progressHistory.Count - 1; i++)
                if (progressHistory[i] == current.ProgressSha256) priorOccurrences++;
            returns = priorOccurrences;
            if (returns >= oscillationReturnThreshold && trailing.Length >= 1)
                return Make(DeveloperLoopKind.OscillatingReversal, trailing.ToArray(), streak, attempted, returns);
        }

        // 5) Repeated no-progress cycle: many distinct actions, same progress.
        if (streak >= noProgressThreshold)
            return Make(DeveloperLoopKind.NoProgressCycle, trailing.ToArray(), streak, attempted);

        return null;
    }

    public static (string Alternative, string NextVerifiableAction) StrategyFor(DeveloperLoopKind kind) => kind switch
    {
        DeveloperLoopKind.RepeatedFailedTool =>
            ("Stop re-running the unchanged failing operation; read the exact diagnostic lines in the retained receipt, fix the root cause in source, then re-verify once.",
             "edit_file fixing the diagnosed cause (changing the diff SHA), followed by one run_tests on the new diff"),
        DeveloperLoopKind.RepeatedReasoning =>
            ("Abandon the repeated line of reasoning; re-derive the next step from the exact diff and the latest test receipt, then act on it.",
             "one concrete edit_file/create_file or run_tests that changes the progress fingerprint (diff SHA or fresh verification on the current diff)"),
        DeveloperLoopKind.RepeatedSemanticAction =>
            ("Stop repeating semantically equivalent reads/searches/recalls; synthesize from the retained receipts already in context and make a concrete change.",
             "edit_file/create_file changing the diff SHA, or run_tests producing fresh evidence bound to the current diff"),
        DeveloperLoopKind.OscillatingReversal =>
            ("Pick one direction and keep it; do not revert without new test evidence. Verify the chosen direction with the focused tests.",
             "run_tests on the kept diff, or a new edit that reaches a progress fingerprint never held before"),
        _ =>
            ("No progress fingerprint change across many turns; choose the smallest verifiable edit that advances the acceptance criteria.",
             "edit_file changing the diff SHA (then run_tests), complete_task only when verification on the exact diff passes, or defer_task only with new blocker evidence"),
    };

    internal static string Hash(string material) =>
        DeveloperAutonomousMissionStore.Sha256Hex(material);

    internal static string NormalizeWords(string text) =>
        Regex.Replace(text.ToLowerInvariant(), @"\s+", " ").Trim();

    private static string NormalizeWordsDigits(string text)
    {
        var digits = Regex.Replace(text.ToLowerInvariant(), @"\d+", "#");
        var collapsed = Regex.Replace(digits, @"\s+", " ").Trim();
        return collapsed.Length > 4000 ? collapsed[..4000] : collapsed;
    }
}
