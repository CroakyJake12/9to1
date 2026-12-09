using Haven.Desktop.Services;
using Haven.Application.Games;
using Haven.Infrastructure.Games;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed partial class GamesWorkspacePage
{
    private readonly Func<string, GodotSourceSnapshot, string, string, Action, CancellationToken, Task<GodotSourceSnapshot?>>? _attachExistingHud;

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
        var original = CaptureHudSceneRebind();
        var scene = original.Source;
        var root = original.Project.Root;
        var action = await PromptSceneNameAsync("Attach HUD", "Game action registered in C#", "Review attachment", "", token);
        if (action is null) return;
        if (action.Length is 0 or > 64 || !action.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))
            throw new InvalidDataException("Enter the named game action from the scene’s C# script.");
        DemandCurrent();
        Label("status", "Checking the saved C# action offline. Your game files are unchanged while you review.");
        var published = await _attachExistingHud!(root, scene, asset!, action, DemandCurrent, token);
        if (published is null)
        {
            Label("status", "HUD not attached. The reviewed files were not changed.");
            return;
        }
        _signalListingChange?.Invoke(root);
        try
        {
            if (await RebindPublishedHudSceneAsync(original, published, token))
                Label("status", "HUD attached and saved. Select Play to try the C# action.");
            else if (!_disposed && !_retiring)
                Label("status", "HUD attached and saved. The current editor was kept; reload the attached scene when ready.");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or InvalidOperationException)
        {
            if (!_disposed && !_retiring)
                Label("status", "HUD attached and saved, but the scene view could not refresh. Reload the scene. " + error.Message);
        }

        void DemandCurrent()
        {
            token.ThrowIfCancellationRequested();
            if (!IsCurrentHudSceneRebind(original) || _contentsBrowser?.SelectedPath != asset)
                throw new UnauthorizedAccessException("The selected scene or HUD changed. Start a new review.");
        }
    }

    internal sealed record HudSceneRebind(GodotProjectSnapshot Project, GodotSourceSnapshot Source, long Revision, string View);

    internal HudSceneRebind CaptureHudSceneRebind() => new(Project(),
        _source ?? throw new InvalidOperationException("Open the saved scene before attaching the HUD."),
        _sourceRevision, _activeView);

    private bool IsCurrentHudSceneRebind(HudSceneRebind original) =>
        !_disposed && !_retiring && !_loadingProject && !_runner.IsRunning && !IsPreview && !HasDirtySource &&
        IsSceneSource && _sourceRevision == original.Revision && ReferenceEquals(_source, original.Source) &&
        ReferenceEquals(_project, original.Project) && _activeView == original.View &&
        (_levelDocument is { } route
            ? route.RelativePath == original.Source.RelativePath &&
                route.ProjectIdentity == GamesLevelDocumentRoute.ProjectIdentityOf(original.Project.Root)
            : !RoutesLevelsToDocuments);

    // Keep the originating document and its exclusive recovery lease. A successful
    // attachment is a multi-file disk transaction, never a new draft or navigation.
    internal async Task<bool> RebindPublishedHudSceneAsync(HudSceneRebind original, GodotSourceSnapshot published,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsCurrentHudSceneRebind(original) || _draftStore is null ||
            published.RelativePath != original.Source.RelativePath || published.Sha256 == original.Source.Sha256)
            return false;
        var root = original.Project.Root;
        var listingVersion = _observeListingVersion?.Invoke(root) ?? 0;
        var project = await _workspace.OpenAsync(root, token);
        var current = await _workspace.ReadAsync(root, published.RelativePath, token);
        await _authorize(token);
        token.ThrowIfCancellationRequested();
        if (!IsCurrentHudSceneRebind(original) || _draftStore is null ||
            _draftStore.Read() is not null || current != published || project.Root != root || project.Truncated ||
            (_observeListingVersion?.Invoke(root) ?? 0) != listingVersion ||
            !project.Files.Any(file => file.RelativePath == current.RelativePath && file.Kind == GodotFileKind.Scene && file.CanEdit))
            return false;

        // Old single-file undo entries cannot roll back an acknowledged four-file
        // attachment. Reset that history without deleting or replacing recovery data.
        _undo.Clear(); _redo.Clear();
        _discardArmed = false;
        _draftTimer.Stop();
        _draftState = "";
        _source = current;
        _sourceRevision++;
        AssignSource();
        PublishRefreshedListing(project, listingVersion);
        RememberSceneLevel(project, current.RelativePath, current.Text);
        ShowSceneDestination();
        PresentSourceContext(current.RelativePath, current.Text);
        Present();
        return true;
    }
}
