using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Haven.Application.Games;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed partial class GamesWorkspacePage
{
    private GamesTaskProject? _project;
    private GamesSourceSnapshot? _source;
    private GamesDraftStore? _draftStore;
    private readonly DispatcherTimer _draftTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private GamesCodeEditor _sourceEditor = null!;
    private bool _syncingSource;
    private Bitmap? _picture;
    private long _listingVersion;
    private bool _discardArmed;
    private bool IsCurrentResource => _creationGalleryOpen && _creationView == "resource" &&
        !_disposed && !_retiring && _source is not null && _project is not null &&
        _project.Id == _canonicalProject?.Id && _project.Root == _canonicalProjectRoot &&
        _source.RelativePath == _studioResourcePath;
    private bool EditableResource => _studioResourcePath.StartsWith("scripts/", StringComparison.Ordinal) ||
        _studioResourcePath.StartsWith("ui/", StringComparison.Ordinal);

    private void MountResourceControls()
    {
        Mount("source-title", new TextBlock());
        Mount("source-notice", new TextBlock());
        var editor = new TextBox();
        Mount("source", editor);
        _sourceEditor = new GamesCodeEditor(editor);
        // TextChanged is posted. Observe Text itself so prepared close and
        // explicit Save cannot race an enqueued edit.
        editor.PropertyChanged += (_, change) =>
        {
            if (!_syncingSource && change.Property == TextBox.TextProperty) EditResource(editor.Text ?? "");
        };
        editor.KeyDown += (_, args) =>
        {
            if (args.Key != Avalonia.Input.Key.Escape) return;
            args.Handled = true;
            NavigateCreationBack();
        };
        void Command(string name, Action action)
        {
            var button = new Button();
            Mount("source-" + name, button);
            button.Click += (_, _) =>
            {
                if (!IsCurrentResource || _busy || _loadingProject) return;
                action();
            };
        }
        Command("back", NavigateCreationBack);
        Command("save", () => _ = SaveStudioResourceAsync());
        Command("discard", DiscardResource);
        Command("help", () => _ = ActAsync("source-help"));
        Command("build", () => _ = ActAsync("source-build"));
        Command("task", () =>
        {
            if (!EditableResource) return;
            Label("status", HasDirtySource ? "Save the draft before binding or submitting a project task." : "");
            PresentProjectTasks();
            _bindings.Set("Games.ResourceTasks", true);
        });
    }

    private void PresentResource()
    {
        var open = IsCurrentResource;
        var editable = open && EditableResource;
        var ready = open && _initialized && !_busy && !_loadingProject;
        _bindings.Set("Games.CreationGallery", _creationGalleryOpen && _creationView != "resource");
        _bindings.Set("Games.SourceOpen", open);
        _bindings.Set("Games.SourceEditable", editable);
        _bindings.Set("Games.SourceHelp", editable && _prepareHelp is not null);
        _bindings.Set("Games.SourceBuild", editable && _resolveBuildScript is not null &&
            GamesBuildScriptHandoff.SupportsSharedDocument(_studioResourcePath));
        var editor = Input("source");
        var text = open ? _studioResourceText : "";
        if (editor.Text != text)
        {
            _syncingSource = true;
            var undo = editor.IsUndoEnabled;
            try
            {
                // A shared editor must not undo into another project's source.
                editor.IsUndoEnabled = false;
                editor.Text = text;
                editor.CaretIndex = 0;
            }
            finally { editor.IsUndoEnabled = undo; _syncingSource = false; }
        }
        _sourceEditor.SetLanguage(open ? _studioResourcePath : null);
        editor.IsReadOnly = !editable || _retiring;
        Enabled("source-back", ready);
        Enabled("source-save", ready && editable && HasDirtySource);
        Enabled("source-discard", ready && editable && HasDirtySource);
        Enabled("source-build", ready && editable && !HasDirtySource);
        Enabled("source-help", ready && editable);
        Enabled("source-task", ready && editable);
        Label("source-title", open ? _studioResourcePath : "");
        Label("source-notice", !open ? "" : _studioResourceNotice.Length > 0 ? _studioResourceNotice :
            editable ? "Edit the source and choose Save source to update the project." : "This asset is read-only.");
    }

    private async Task OpenSavedDocumentAsync(CancellationToken token)
    {
        var identity = _levelDocument?.ProjectIdentity ?? _codeDocument?.ProjectIdentity ?? _pictureDocument?.ProjectIdentity;
        var root = (_preferences.CanonicalProjects ?? []).SingleOrDefault(path =>
            GamesLevelDocumentRoute.ProjectIdentityOf(path) == identity)
            ?? throw new InvalidDataException("Open this game from its project file in the current profile before opening the document.");
        var listing = _canonicalListings.SingleOrDefault(item => SameCanonicalRoot(item.Root, root));
        if (listing is not { IsValid: true }) throw new InvalidDataException("The selected game is no longer available.");
        await OpenCanonicalAsync(root, token, savePreference: false, restored: false);
        if (_canonicalProject is not { } project || listing.Id != project.Id)
            throw new InvalidDataException("The selected project changed. Reopen it from Games.");
        if (_levelDocument is { } level)
        {
            var scene = project.Scenes.SingleOrDefault(item => item.Path == level.RelativePath)
                ?? throw new InvalidDataException("The requested scene is no longer part of this game.");
            _canonicalSelectedSceneId = scene.Id;
            await RefreshCanonicalAsync(root, token);
            if (_canonicalSelectedSceneId != scene.Id || _canonicalProject?.Id != project.Id)
                throw new InvalidDataException("The requested scene changed while opening the document.");
            _canonicalSelectedEntity = _canonicalEntities.FirstOrDefault();
            return;
        }

        if (_codeDocument is { } code)
        {
            if (!code.RelativePath.StartsWith("scripts/", StringComparison.Ordinal))
                throw new InvalidDataException("Choose a script stored under scripts/ in the project.");
            await LoadStudioResourceAsync(code.RelativePath, token);
        }
        else if (_pictureDocument is { } picture)
        {
            var bytes = await _canonicalStore.ReadPictureResourceAsync(root, project.Id, picture.RelativePath, token);
            await _authorize(token);
            using var input = new MemoryStream(bytes, writable: false);
            _picture = Bitmap.DecodeToWidth(input, 1600);
            _creationView = "picture";
            _creationGalleryOpen = true;
        }
        BuildCreationGallery();
    }

    private Control BuildProjectPicture()
    {
        var header = BuildGalleryHeader("Project asset", _pictureDocument!.Title,
            "Read-only preview of the selected project image.", false, false, false);
        return BuildGalleryFrame(header, new Image { Source = _picture, Stretch = Stretch.Uniform });
    }

    private async Task OpenGalleryDocumentAsync(string root, string path)
    {
        if (!_initialized || _disposed || _retiring || _busy || _loadingProject ||
            !_creationGalleryOpen || root != _canonicalProjectRoot || !CanLeaveResource()) return;
        if (_navigate is null || !(GamesCodeDocumentRoute.IsCodePath(path) ||
            GamesPictureDocumentRoute.IsPicturePath(path) || GamesLevelDocumentRoute.IsLevelPath(path)))
        {
            await OpenStudioResourceAsync(path);
            return;
        }

        var project = _canonicalProject;
        var settlement = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _action = settlement.Task;
        _busy = true;
        var token = _lifetime.Token;
        try
        {
            await _authorize(token);
            var current = await _canonicalStore.OpenProjectAsync(root, token);
            await _authorize(token);
            token.ThrowIfCancellationRequested();
            if (_disposed || _retiring || !_creationGalleryOpen || root != _canonicalProjectRoot ||
                !ReferenceEquals(project, _canonicalProject) || current.Id != project?.Id)
                throw new InvalidOperationException("The game changed. Reopen its project resources.");
            DemandSaved();
            var address = GamesLevelDocumentRoute.IsLevelPath(path) ? GamesLevelDocumentRoute.For(root, path)
                : GamesPictureDocumentRoute.IsPicturePath(path) ? GamesPictureDocumentRoute.For(root, path)
                : GamesCodeDocumentRoute.For(root, path);
            if (!_navigate(address.Value, settlement.Task))
                throw new InvalidOperationException("The host could not open this project file. Try again from Games.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidDataException or GamesCanonicalException or
            JsonException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or FormatException)
        {
            if (!_disposed && !_retiring) SetCreationNotice(error.Message, true);
        }
        finally
        {
            _busy = false;
            try { if (!_disposed && !_retiring) { BuildCreationGallery(); Present(); } }
            finally { settlement.TrySetResult(); }
        }
    }

    private async Task OpenStudioResourceAsync(string relativePath)
    {
        if (_busy || _disposed || _retiring || !_creationGalleryOpen || _canonicalProjectRoot is null || !CanLeaveResource()) return;
        _busy = true;
        try
        {
            await LoadStudioResourceAsync(relativePath, _lifetime.Token);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidDataException or GamesCanonicalException or
            JsonException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            SetCreationNotice(error.Message, true);
        }
        finally
        {
            _busy = false;
            if (!_disposed && !_retiring) { BuildCreationGallery(); Present(); }
        }
    }

    private async Task LoadStudioResourceAsync(string relativePath, CancellationToken token)
    {
        DemandSaved();
        var root = _canonicalProjectRoot ?? throw new InvalidOperationException("Open a game first.");
        var project = _canonicalProject ?? throw new InvalidOperationException("Open a game first.");
        var version = _observeListingVersion?.Invoke(root) ?? 0;
        await _authorize(token);
        var text = await _canonicalStore.ReadResourceAsync(root, relativePath, token);
        var current = await _canonicalStore.OpenProjectAsync(root, token);
        await _authorize(token);
        token.ThrowIfCancellationRequested();
        if (_disposed || _retiring || !ReferenceEquals(_canonicalProject, project) || _canonicalProjectRoot != root ||
            current.Id != project.Id || current.Name != project.Name || text.Contains('\0'))
            throw new InvalidDataException("The source or its project changed. Reopen the game to review it.");
        var saved = GamesSourceSnapshot.FromText(relativePath, text);
        GamesDraftStore? journal = null;
        try
        {
            if (!relativePath.StartsWith("assets/", StringComparison.Ordinal))
                journal = new GamesDraftStore(_statePath, root, project.Id, relativePath);
            var recovered = journal?.Read();
            if (recovered?.Text == text) { journal!.Clear(); recovered = null; }
            ReleaseResource();
            _project = new(root, project.Name, project.Id);
            _source = recovered?.Base ?? saved;
            _studioResourcePath = relativePath;
            _studioResourceText = recovered?.Text ?? text;
            _listingVersion = version;
            _studioResourceNotice = recovered is null ? "" : recovered.Base == saved
                ? "Recovered a local draft. Review it before saving."
                : "The file changed on disk. Copy your recovered draft before reloading. Saving cannot overwrite the external change.";
            _draftStore = journal;
            journal = null;
            _creationView = "resource";
            _creationGalleryOpen = true;
        }
        finally { journal?.Dispose(); }
    }

    internal void CheckPublishedSource()
    {
        if (!IsCurrentResource || _observeListingVersion is null || _busy ||
            _listingVersion == _observeListingVersion(_project!.Root)) return;
        _listingVersion = _observeListingVersion(_project.Root);
        _studioResourceNotice = "Project files changed in another tab. Review the saved file before continuing.";
        BuildCreationGallery();
    }

    private void EditResource(string value)
    {
        if (!IsCurrentResource || !EditableResource || _studioResourceText == value) return;
        _studioResourceText = value;
        _sourceRevision++;
        _discardArmed = false;
        _studioResourceNotice = HasDirtySource ? "Unsaved changes" : "";
        if (!_draftTimer.IsEnabled) _draftTimer.Start();
        PresentResource();
        PresentProjectTasks();
    }

    internal void PersistDraftNow()
    {
        _draftTimer.Stop();
        if (_draftStore is null || _source is null) return;
        try
        {
            if (HasDirtySource) _draftStore.Write(_source, _studioResourceText);
            else _draftStore.Clear();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            _studioResourceNotice = "Could not update the local recovery copy. " + error.Message;
            Label("status", _studioResourceNotice);
            PresentResource();
        }
    }

    private bool CanLeaveResource()
    {
        if (_busy) return false;
        if (HasDirtySource)
        {
            PersistDraftNow();
            _studioResourceNotice = "Save or discard this draft before leaving the source editor.";
            BuildCreationGallery();
            return false;
        }
        ReleaseResource();
        return true;
    }

    private void ReleaseResource()
    {
        if (_draftTimer.IsEnabled) PersistDraftNow();
        _draftStore?.Dispose();
        _draftStore = null;
        _picture?.Dispose();
        _picture = null;
        _project = null;
        _source = null;
        _studioResourceText = _studioResourcePath = _studioResourceNotice = "";
        _sourceSession++;
        _sourceRevision++;
        _discardArmed = false;
        _bindings.Set("Games.ResourceTasks", false);
        InvalidateChangedProjectTaskSelection();
    }

    private void DiscardResource()
    {
        if (_busy || !IsCurrentResource) return;
        if (HasDirtySource && !_discardArmed)
        {
            _discardArmed = true;
            _studioResourceNotice = "Discard the draft and its local recovery copy? Choose Discard again to confirm.";
            BuildCreationGallery();
            return;
        }
        try
        {
            _draftStore?.Clear();
            _studioResourceText = _source!.Text;
            NavigateCreationBack();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _studioResourceNotice = "Could not remove the recovery copy. " + error.Message;
            BuildCreationGallery();
        }
    }

    private async Task SaveStudioResourceAsync()
    {
        if (_busy || !IsCurrentResource || !EditableResource) return;
        var project = _project!;
        var source = _source!;
        var text = _studioResourceText;
        _busy = true;
        PresentResource();
        var committed = false;
        try
        {
            var captured = GamesSourceSnapshot.FromText(source.RelativePath, text);
            await _authorize(_lifetime.Token);
            if (!IsCurrentResource || !ReferenceEquals(source, _source)) throw new InvalidOperationException("The source changed before save.");
            await _canonicalStore.WriteReviewedResourceAsync(project.Root, project.Id, source.RelativePath,
                source.Text, text, _lifetime.Token);
            committed = true;
            _source = captured;
            _discardArmed = false;
            _sourceRevision++;
            _listingVersion = _signalListingChange?.Invoke(project.Root) ?? 0;
            _draftTimer.Stop();
            if (HasDirtySource) _draftStore?.Write(captured, _studioResourceText);
            else _draftStore?.Clear();
            await _authorize(_lifetime.Token);
            await RefreshCanonicalAsync(project.Root, _lifetime.Token);
            _studioResourceNotice = HasDirtySource ? "Saved the reviewed version. New edits are still unsaved."
                : "Saved " + source.RelativePath + ".";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or GamesCanonicalException or
            UnauthorizedAccessException or OperationCanceledException or InvalidOperationException or ArgumentException)
        {
            _studioResourceNotice = (committed ? "The file was written, but refresh or draft recovery failed. "
                : "Could not save the source. ") + error.Message;
        }
        finally
        {
            _busy = false;
            if (!_disposed && !_retiring)
            {
                Label("status", _studioResourceNotice);
                BuildCreationGallery();
                Present();
            }
        }
    }

    private GamesSourceHelpRequest HelpRequest() => new(_project!.Root, _project.Name, _source!.RelativePath,
        _source.Sha256, _studioResourceText, HasDirtySource, _sourceRevision);

    internal bool IsHelpRequestCurrent(GamesSourceHelpRequest request) => IsCurrentResource && request == HelpRequest();

    private async Task PrepareSourceHelpAsync(CancellationToken token)
    {
        if (!IsCurrentResource || _prepareHelp is null) throw new InvalidOperationException("Chat drafts are unavailable.");
        var request = HelpRequest();
        var route = await _prepareHelp(request, token);
        if (!IsHelpRequestCurrent(request) || _navigate?.Invoke(route, _action!) != true)
            throw new InvalidOperationException("The unsent draft was prepared. Open it from Chat to review it.");
    }

    private async Task OpenSourceInBuildAsync(CancellationToken token)
    {
        DemandSaved();
        if (!IsCurrentResource || _resolveBuildScript is null || !GamesBuildScriptHandoff.SupportsSharedDocument(_studioResourcePath))
            throw new InvalidOperationException("This source cannot be opened in Build.");
        var request = HelpRequest();
        var decision = await _resolveBuildScript(request.ProjectRoot, request.RelativePath, token);
        await _authorize(token);
        if (!IsHelpRequestCurrent(request)) throw new InvalidOperationException("Review your current source before opening Build.");
        if (decision.FilesNotInitialized) throw new InvalidOperationException(GamesBuildScriptHandoff.FilesSetupNotice);
        if (decision.Declined != GamesBuildScriptHandoff.DeclinedApproval.None)
            throw new InvalidOperationException(GamesBuildScriptHandoff.DeclineNotice(decision.Declined));
        if (decision.Address is null || _navigate?.Invoke(decision.Address.ToString(), _action!) != true)
            throw new InvalidOperationException("The host could not open this project document in Build.");
    }
}
