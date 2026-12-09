using Haven.Application.Games;
using Haven.Infrastructure.Games;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed partial class GamesWorkspacePage
{
    private readonly Func<string, GodotSourceSnapshot, string, string, Action, CancellationToken, Task<bool>>? _attachExistingHud;

    private bool CanReviewExistingHud(string? path)
    {
        if (_attachExistingHud is null || !GamesHudSetupBuildProof.HasInstalledReleaseTrust
            || path?.Split('/') is not ["Hud", var name] || name.Length is <= 4 or > 56
            || !name.EndsWith(".cui", StringComparison.Ordinal)
            || !name[..^4].All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            || _disposed || _retiring || !IsSceneSource || IsPreview || HasDirtySource || _runner.IsRunning
            || _sceneDocument is not { IsEditable: true } document
            || _project is not { Truncated: false } project || _pendingHudReview is not null
            || GamesSavedHudPlayDeclaration.HasCanonicalOptIn(document.SourceText)
            || !project.Files.Any(file => file.RelativePath == path)
            || !GamesCsharpGameplay.IsGameplayProject(project)
            || GamesCsharpGameplay.LocateProject(project).RelativePath is not { } csproj || csproj.Contains('/'))
            return false;
        try { return project.Files.Any(file => file.RelativePath == document.ReadHudRootScript()); }
        catch (InvalidDataException) { return false; }
    }

    private async Task AttachExistingHudAsync(CancellationToken token)
    {
        var asset = _contentsBrowser?.SelectedPath;
        if (!CanReviewExistingHud(asset))
            throw new InvalidOperationException("Choose a saved CUI file and a saved scene with a C# root script.");
        var scene = _source ?? throw new InvalidOperationException("Open the saved scene before attaching the HUD.");
        var revision = _sourceRevision;
        var root = Project().Root;
        var action = await PromptSceneNameAsync("Attach HUD", "Game action registered in C#", "Review attachment", "", token);
        if (action is null) return;
        if (action.Length is 0 or > 64 || !action.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))
            throw new InvalidDataException("Enter the named game action from the scene’s C# script.");
        DemandCurrent();
        Label("status", "Checking the saved C# action offline. Your game files are unchanged while you review.");
        var published = await _attachExistingHud!(root, scene, asset!, action, DemandCurrent, token);
        if (!published)
        {
            Label("status", "HUD not attached. The reviewed files were not changed.");
            return;
        }
        DemandCurrent();
        // Reopen only the same reviewed normal scene. Do not start the game
        // or create a new file, project registration, or unacknowledged draft.
        _signalListingChange?.Invoke(root);
        await OpenProjectAsync(root, token, restoreFile: scene.RelativePath);
        Label("status", "HUD attached and saved. Select Play to try the C# action.");

        void DemandCurrent()
        {
            token.ThrowIfCancellationRequested();
            DemandUnchangedSource(revision);
            if (!ReferenceEquals(_source, scene) || Project().Root != root
                || _contentsBrowser?.SelectedPath != asset || HasDirtySource || IsPreview || _disposed || _retiring)
                throw new UnauthorizedAccessException("The selected scene or HUD changed. Start a new review.");
        }
    }
}
