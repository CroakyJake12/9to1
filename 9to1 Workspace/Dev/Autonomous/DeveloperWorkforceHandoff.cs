using System.Text.Json;
using static HavenOS.Apps.Dev.Autonomous.DeveloperAutonomousMissionStore;

namespace HavenOS.Apps.Dev.Autonomous;

public sealed partial class DeveloperWorkforceJournal
{
    public sealed record Suggestion(Guid SourceId, string PatchHash, string Assistant, string Report, string Brief);
    private string Inbox => Path.Combine(_root, "suggestion.json");

    private static void DemandSafeText(string? text, int maximum)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > maximum || text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')) ||
            DeveloperWorkforceRedaction.ContainsSecret(text))
            throw new InvalidDataException("The handoff includes an invalid or protected value.");
    }

    public Suggestion? ReadSuggestion()
    {
        if (!File.Exists(Inbox)) return null;
        if (new FileInfo(Inbox) is { Length: > 65536 } or { LinkTarget: not null })
            throw new InvalidDataException("The proposed brief needs review.");
        var result = JsonSerializer.Deserialize<Suggestion>(File.ReadAllBytes(Inbox), Format)
            ?? throw new InvalidDataException("The proposed brief needs review.");
        DemandSafeText(result.Assistant, 128);
        DemandSafeText(result.Report, 1600);
        DemandSafeText(result.Brief, 2000);
        return result;
    }

    public sealed record Setup(Guid Id, string Folder, string Paths, string Brief, string? RouteStamp);
    private string Draft => Path.Combine(_root, "draft.json");

    public Setup? ReadDraft()
    {
        if (!File.Exists(Draft)) return null;
        if (new FileInfo(Draft) is { Length: > 131072 } or { LinkTarget: not null })
            throw new InvalidDataException("Review the saved Workforce draft.");
        return JsonSerializer.Deserialize<Setup>(File.ReadAllBytes(Draft), Format)
            ?? throw new InvalidDataException("The draft is incomplete.");
    }

    public Setup SaveDraft(Setup? current, string folder, string paths, string brief, string? route, Suggestion? suggestion = null)
    {
        using var lease = Acquire();
        if (Read() != null || ReadDraft() != current || suggestion != null && ReadSuggestion() != suggestion)
            throw new InvalidOperationException("The saved task changed. Refresh Workforce before saving.");
        var draft = CreateDraft(folder, paths, brief, route);
        Atomic(Draft, JsonSerializer.SerializeToUtf8Bytes(draft, Format));
        if (suggestion != null) File.Move(Inbox, Path.Combine(_root, "opened-" + draft.Id.ToString("N") + ".json"));
        return draft;
    }

    private static Setup CreateDraft(string folder, string paths, string brief, string? route)
    {
        if (folder.Length > 2048 || paths.Length > 3000 || brief.Length > 3000 ||
            DeveloperWorkforceRedaction.ContainsSecret(folder + "\n" + paths + "\n" + brief))
            throw new InvalidDataException("Use a shorter draft without credentials.");
        return new Setup(Guid.NewGuid(), folder, paths, brief, route);
    }

    // Called under the same journal lease as inspect. Save the exact ranges
    // first so a crash cannot lose the brief or expand a selection on reopen.
    public Setup EditScope(DeveloperWorkforceRun run)
    {
        DemandCurrent(run);
        if (run.Phase != DeveloperWorkforcePhase.Scope || run.Attempts != 0)
            throw new InvalidOperationException("Only an unsent task can return to a draft.");
        var rows = run.Tree.Parts.Select(p => new DeveloperWorkforceWorktree.Selection(p.Path, p.First, p.Last));
        var draft = CreateDraft(run.Tree.Root, string.Join("\n", rows), run.Brief, run.RouteStamp);
        if (ReadDraft() is { } prior)
        {
            // Resume only an identical draft if archiving was interrupted.
            draft = draft with { Id = prior.Id };
            if (draft != prior) throw new InvalidOperationException("A different draft is already saved. Refresh Workforce.");
        }
        else Atomic(Draft, JsonSerializer.SerializeToUtf8Bytes(draft, Format));
        Archive(run);
        return draft;
    }

    public void FinishDraft(Setup? current)
    {
        if (current != null && ReadDraft() == current)
            File.Move(Draft, Path.Combine(_root, "used-" + current.Id.ToString("N") + ".json"));
    }

    public void SaveSuggestion(DeveloperWorkforceRun run, Suggestion suggestion)
    {
        using var lease = Acquire();
        DemandCurrent(run);
        if (run.Phase != DeveloperWorkforcePhase.Checkpoint || suggestion.SourceId != run.Id ||
            run.Build == null || suggestion.PatchHash != run.Build.DeltaHash)
            throw new InvalidOperationException("Open the current checkpoint before proposing a follow-up.");
        DemandSafeText(suggestion.Assistant, 128);
        DemandSafeText(suggestion.Report, 1600);
        DemandSafeText(suggestion.Brief, 2000);
        if (ReadSuggestion() != null) throw new InvalidOperationException("Open the existing suggestion in Build first.");
        Atomic(Inbox, JsonSerializer.SerializeToUtf8Bytes(suggestion, Format));
    }

    // These operations consume only the exact outputs the application owns.
    // A task packet cannot supply another filename or an arbitrary path.
    public string InspectCheckpoint(DeveloperWorkforceRun run)
    {
        DemandCurrent(run);
        if (run.Phase != DeveloperWorkforcePhase.Checkpoint || run.Build is not { Success: true } build ||
            !run.Approved || Sha256Hex(run.Diff) != build.DeltaHash ||
            run.Patch != Path.Combine(Folder(run), "reviewed-" + build.DeltaHash[..12] + ".patch") ||
            new DirectoryInfo(Folder(run)).LinkTarget != null ||
            new FileInfo(run.Patch) is { LinkTarget: not null } or { Length: > 160000 } ||
            File.ReadAllText(run.Patch) != run.Diff)
            throw new InvalidDataException("The saved patch no longer matches the reviewed diff.");
        return $"Reviewed patch matched its saved digest. {run.Changes.Length} file(s) changed. No merge is attested.";
    }

    public string InspectPublish(DeveloperWorkforceRun run)
    {
        DemandCurrent(run);
        if (run.Phase != DeveloperWorkforcePhase.Checkpoint || run.Build is not { Success: true } build ||
            Sha256Hex(run.Diff) != build.DeltaHash || Path.GetDirectoryName(build.Folder) != Folder(run) ||
            !Path.GetFileName(build.Folder).StartsWith("build-", StringComparison.Ordinal) ||
            new DirectoryInfo(Folder(run)).LinkTarget != null || new DirectoryInfo(build.Folder).LinkTarget != null)
            throw new InvalidDataException("This checkpoint has no matching guarded publish.");
        var receipt = Path.Combine(build.Folder, "publish.log.guard.json");
        var desktop = Path.Combine(build.Folder, "desktop");
        if (new FileInfo(receipt) is { LinkTarget: not null } or { Length: > 65536 } || new DirectoryInfo(desktop).LinkTarget != null ||
            !File.Exists(Path.Combine(desktop, "Haven.dll")) || !File.Exists(Path.Combine(desktop, "Haven")))
            throw new InvalidDataException("The guarded publish is no longer available.");
        if (build.OutputDigest != null && DeveloperWorkforceBuild.OutputDigest(build.Folder) != build.OutputDigest)
            throw new InvalidDataException("Published files no longer match their build.");
        using var document = JsonDocument.Parse(File.ReadAllBytes(receipt));
        var root = document.RootElement;
        var command = root.GetProperty("command").EnumerateArray().Select(value => value.GetString()).ToArray();
        if (command is not [_, "publish", DeveloperWorkforceWorktree.Desktop, .., "-o", var output] || output != desktop ||
            root.GetProperty("exit_code").GetInt32() != 0 || root.GetProperty("result").GetString() != "OK" ||
            root.GetProperty("floor_mib").GetInt32() != 12000)
            throw new InvalidDataException("The receipt does not match this build.");
        return $"Guarded desktop publish exited 0 in {root.GetProperty("seconds").GetDouble():F1} seconds. App and library present. This does not certify a live UI check.";
    }
}
