namespace Haven.Application.Games;

// This class describes byte/progress consistency only. It is not a file owner,
// journal reader, approval, authenticated witness or automatic recovery decision.
public enum GamesHudRecoveryProgress
{
    Hold,
    MatchesRecordedPrefix,
    OneUnrecordedEffectToInvestigate,
    MatchesTerminalRecord
}

public enum GamesHudRecoveryObservedKind { Absent, Regular, Unavailable }

public sealed record GamesHudRecoveryObservedFile(string Path, GamesHudRecoveryObservedKind Kind, string? Sha256);

public sealed record GamesHudRecoveryFileEffect(string Path, string? BeforeSha256, string AfterSha256);

public sealed record GamesHudRecoveryJournalCursor(int DurableRecordedEffects, bool Terminal);

public static class GamesHudAttachmentRecoveryShape
{
    // Receipt identities are read-only. No runtime is installed from a recovery record.
    public const string CompanionPath = "GameCuiHud.cs";
    public const string CompanionSha256 = "bd7b3f615706cf3de5773bf989c444464cc8b89c2e73764df5730f150be7a2a7";
    public const string PinnedRuntimeManifestSha256 = "2a2624e39422f3d2defdf152335466e25cca42041f6d062810778aea2db162cc";

    // Every accepted existing-project review must treat the scene as the last
    // activation step. Package custody sits outside this project effect ledger;
    // it must be separately resolved and pinned by the actual scope owner.
    public static IReadOnlyList<GamesHudRecoveryFileEffect> ClosedFootprint(string projectFile, string scene,
        string companionSha, string manifestSha, string projectBefore, string projectAfter,
        string sceneBefore, string sceneAfter)
    {
        if (!SafePath(projectFile, ".csproj") || projectFile.Contains('/') || !SafePath(scene, ".scene")
            || !new[] { companionSha, manifestSha, projectBefore, projectAfter, sceneBefore, sceneAfter }.All(ValidSha)
            || projectBefore == projectAfter || sceneBefore == sceneAfter)
            throw new InvalidDataException("The attachment review does not identify an exact saved project and scene change.");
        return Array.AsReadOnly<GamesHudRecoveryFileEffect>(
        [
            new(CompanionPath, null, companionSha),
            new("Hud/9to1-game-hud-runtime.sha256", null, manifestSha),
            new(projectFile, projectBefore, projectAfter),
            new(scene, sceneBefore, sceneAfter)
        ]);
    }

    public static GamesHudRecoveryProgress Inspect(IReadOnlyList<GamesHudRecoveryFileEffect> expected,
        GamesHudRecoveryJournalCursor journal, IReadOnlyList<GamesHudRecoveryObservedFile> observed)
    {
        if (expected is null || observed is null || journal is null || expected.Count != 4 || observed.Count != expected.Count
            || journal.DurableRecordedEffects < 0 || journal.DurableRecordedEffects > expected.Count
            || journal.Terminal && journal.DurableRecordedEffects != expected.Count)
            return GamesHudRecoveryProgress.Hold;

        // No writable plan is returned. Ordered observation exists solely to tell
        // an already trusted owner which candidate to verify with native identity,
        // retained authorization and durable journal custody. Matching content
        // never proves the prior native effect or grants re-publication.
        var afterPrefix = 0;
        var seenBefore = false;
        for (var i = 0; i < expected.Count; i++)
        {
            var effect = expected[i];
            var actual = observed[i];
            if (effect is null || actual is null || effect.Path != actual.Path || (i == 0 &&
                    (effect.Path != CompanionPath || effect.BeforeSha256 is not null))
                || (i == 1 && (effect.Path != "Hud/9to1-game-hud-runtime.sha256" || effect.BeforeSha256 is not null))
                || (i == 2 && (!SafePath(effect.Path, ".csproj") || effect.Path.Contains('/') || !ValidSha(effect.BeforeSha256)))
                || (i == 3 && (!SafePath(effect.Path, ".scene") || !ValidSha(effect.BeforeSha256)))
                || !ValidSha(effect.AfterSha256) || effect.AfterSha256 == effect.BeforeSha256)
                return GamesHudRecoveryProgress.Hold;
            var after = actual.Kind == GamesHudRecoveryObservedKind.Regular && actual.Sha256 == effect.AfterSha256;
            var before = effect.BeforeSha256 is null
                ? actual.Kind == GamesHudRecoveryObservedKind.Absent && actual.Sha256 is null
                : actual.Kind == GamesHudRecoveryObservedKind.Regular && actual.Sha256 == effect.BeforeSha256;
            if (after && !seenBefore) afterPrefix++;
            else if (before) seenBefore = true;
            else return GamesHudRecoveryProgress.Hold; // skip, unknown or unreadable, never treated as absence
        }

        if (journal.Terminal)
            return afterPrefix == expected.Count ? GamesHudRecoveryProgress.MatchesTerminalRecord : GamesHudRecoveryProgress.Hold;
        if (afterPrefix == journal.DurableRecordedEffects) return GamesHudRecoveryProgress.MatchesRecordedPrefix;
        return afterPrefix == journal.DurableRecordedEffects + 1
            ? GamesHudRecoveryProgress.OneUnrecordedEffectToInvestigate : GamesHudRecoveryProgress.Hold;
    }

    private static bool SafePath(string? path, string extension) => path is not null
        && GamesCanonicalFormat.IsProjectRelativePath(path) && path.EndsWith(extension, StringComparison.Ordinal);
    private static bool ValidSha(string? s) => s is { Length: 64 } && s.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');
}
