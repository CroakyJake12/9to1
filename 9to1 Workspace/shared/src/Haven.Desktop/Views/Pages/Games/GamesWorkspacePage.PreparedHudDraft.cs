using Haven.Application.Games;
using Haven.Infrastructure.Games;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed partial class GamesWorkspacePage
{
    private sealed record PreparedHudReview(GodotSourceSnapshot Scene, long SourceRevision, GamesPreparedStarterHudDraft Capture);
    private PreparedHudReview? _pendingHudReview;
    private PreparedHudReview? _appliedHudReview;

    private bool CanReviewPreparedHud(string? path) => GamesPreparedStarterHudDraft.IsPreparedReviewEnabled && path == GamesPreparedStarterHudDraft.Asset
        && IsSceneSource && !IsPreview && _sceneDocument is { IsEditable: true }
        && _project is { Truncated: false } prepared && prepared.Files.Any(file => file.RelativePath == "GamesHudStarter.csproj")
        && prepared.Files.Any(file => file.RelativePath == "StarterGame.cs") && !HasDirtySource && !_runner.IsRunning
        && !_disposed && !_retiring && _pendingHudReview is null;

    private async Task ReviewPreparedHudAsync(CancellationToken token)
    {
        var path = _contentsBrowser?.SelectedPath;
        if (!CanReviewPreparedHud(path)) throw new InvalidOperationException("Open and save the starter scene before attaching its HUD.");
        var current = _source!;
        var revision = _sourceRevision;
        var root = Project().Root;
        GamesPreparedStarterHudDraft? capture = null;
        try
        {
            capture = await GamesPreparedStarterHudDraft.ReviewAsync(Project(), current, path!, token);
            DemandUnchangedSource(revision);
            if (!ReferenceEquals(_source, current) || Project().Root != root
                || _contentsBrowser?.SelectedPath != path || !CanReviewPreparedHud(path))
                throw new InvalidDataException("The selected scene or HUD changed. Start a new review.");
            _pendingHudReview = new(current, revision, capture);
            Label("hud-attach-detail", $"{path} → {current.RelativePath}\nButton: {capture.AssetLabel}\nThis adds one HUD to the scene draft. It does not install anything or save any files.");
            capture = null;
            Present();
            FocusWhenAvailable("hud-attach-apply", () => _pendingHudReview is not null);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or System.Xml.XmlException)
        { RevealPreparedHudFailure(error); throw; }
        finally { capture?.Dispose(); }
    }

    private async Task ApplyPreparedHudReviewAsync(CancellationToken token)
    {
        var review = _pendingHudReview ?? throw new InvalidOperationException("Review the prepared HUD before adding it.");
        _pendingHudReview = null;
        var retained = false;
        try
        {
            DemandUnchangedSource(review.SourceRevision);
            if (!ReferenceEquals(_source, review.Scene) || !CanReviewPreparedHud(GamesPreparedStarterHudDraft.Asset))
                throw new InvalidDataException("The saved scene changed since review. No changes were made.");
            var text = await review.Capture.ApplyReviewOnceAsync(Project().Root, review.Scene.RelativePath, review.Scene.Sha256, token);
            DemandUnchangedSource(review.SourceRevision);
            if (!ReferenceEquals(_source, review.Scene) || Project().Root != review.Capture.ProjectRoot
                || HasDirtySource || IsPreview) throw new InvalidDataException("The scene changed since review. No changes were made.");
            _appliedHudReview?.Capture.Dispose();
            _appliedHudReview = review; retained = true;
            PushUndo(Input("source").Text ?? "");
            Input("source").Text = text;
            UpdateAuthoringDocument();
            PresentAuthoring(); PresentSource(); Present();
            Label("status", "HUD attached in the scene draft. Use Save scene to make it available in Play.");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { RevealPreparedHudFailure(error); throw; }
        finally { if (!retained) review.Capture.Dispose(); }
    }

    private async Task DemandPreparedHudDraftSaveAsync(GodotSourceSnapshot saved, string draft, CancellationToken token)
    {
        if (GamesSavedHudPlayDeclaration.HasCanonicalOptIn(saved.Text)
            || !GamesSavedHudPlayDeclaration.HasCanonicalOptIn(draft)) return;
        var review = _appliedHudReview;
        if (review is null || !ReferenceEquals(_source, saved) || !ReferenceEquals(review.Scene, saved)
            || Project().Root != review.Capture.ProjectRoot || saved.RelativePath != review.Capture.ScenePath)
            throw new InvalidDataException("Review this saved HUD attachment again before saving the scene.");
        var proposed = GodotSceneDocument.Parse(Project().Root, saved.RelativePath, draft).ReadCanonicalSavedHud();
        var reviewed = GodotSceneDocument.Parse(Project().Root, saved.RelativePath, review.Capture.Draft).ReadCanonicalSavedHud();
        if (proposed != reviewed)
            throw new InvalidDataException("The HUD attachment changed after review. Undo it and review again before saving.");
        await review.Capture.DemandStillCurrentAsync(token);
        if (!ReferenceEquals(_source, saved) || Input("source").Text != draft)
            throw new InvalidDataException("The scene draft changed during the HUD check. Review before saving.");
    }

    private void CancelPreparedHudReview()
    {
        _pendingHudReview?.Capture.Dispose();
        _pendingHudReview = null;
        Present();
    }

    private void RetirePreparedHudReviews()
    {
        _pendingHudReview?.Capture.Dispose(); _pendingHudReview = null;
        _appliedHudReview?.Capture.Dispose(); _appliedHudReview = null;
    }

    private void RevealPreparedHudFailure(Exception error)
    {
        _showOutput = true;
        Label("diagnostic-summary", "The HUD was not attached. No saved files changed.");
        Input("output").Text = error is System.ComponentModel.Win32Exception
            ? "The scene, HUD or setup changed on disk. Open the saved scene and review its HUD again."
            : error.Message;
    }
}
