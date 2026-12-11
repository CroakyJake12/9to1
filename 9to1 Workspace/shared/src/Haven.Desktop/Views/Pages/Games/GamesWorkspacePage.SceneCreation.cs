using Avalonia.Controls;
using Haven.Application.Games;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed partial class GamesWorkspacePage
{
    private sealed record SceneTemplate(string Label, string View, string Text)
    { public override string ToString() => Label; }

    private static readonly SceneTemplate[] SceneTemplates =
    [
        new("2D · Node2D", "2d", "[gd_scene format=3]\n\n[node name=\"World\" type=\"Node2D\"]\n"),
        // User-facing CUI name; the internal engine root type below is storage
        // only and existing scenes keep their format untouched.
        new("UI · CUI Canvas", "ui", "[gd_scene format=3]\n\n[node name=\"UI\" type=\"Control\"]\n"
            + "layout_mode = 3\nanchors_preset = 15\nanchor_right = 1.0\nanchor_bottom = 1.0\n"
            + "grow_horizontal = 2\ngrow_vertical = 2\n"),
        new("3D · Node3D", "3d", "[gd_scene format=3]\n\n[node name=\"World\" type=\"Node3D\"]\n")
    ];

    private sealed record SceneCreationRequest(GodotProjectSnapshot? Project, GodotSourceSnapshot? Source,
        long Revision, string Path, string? Folder, SceneTemplate? Template, bool FromPreview,
        GodotLevelLightingStyle Lighting);
    private string? _sceneCreationRoot;
    // The folder the dialog was opened from, not the browser's later folder. A
    // bare level name belongs here; a path typed by the owner stays project-relative.
    private string? _sceneCreationFolder;
    // The dialog opened from Contents belongs to the folder being browsed: its
    // destination line and its own suggestion follow that folder live. A path the
    // owner typed is preserved, so this is tracked as suggestion state, not input.
    private bool _sceneCreationFollowsContents;
    private string _sceneCreationSuggestionFile = "";
    private string? _sceneCreationSuggestedPath;
    // The destination and action that opened the dialog. Closing it must return
    // the owner to the destination they were using (Contents stays Contents)
    // and give focus back to the control they pressed, not jump to Scene.
    private string _sceneCreationOrigin = "";
    private string _sceneCreationReturnFocus = "new-scene";

    private void MountSceneCreationControls()
    {
        Mount("scene-create-path", new TextBox());
        Mount("scene-create-type", new ComboBox { ItemsSource = SceneTemplates, SelectedIndex = 0 });
        Mount("scene-create-lighting", new ComboBox
        {
            ItemsSource = new[] { "In World", "Lit" }, SelectedIndex = 0
        });
        Mount("scene-create-project", new TextBlock()); Mount("scene-create-help", new TextBlock());
        Mount("scene-create-notice", new TextBlock());
        var button = new Button(); Mount("create-scene", button);
        button.Click += async (_, _) => await ActAsync("create-scene");
    }

    /// <summary>Reveals the contextual Create level dialog. From Contents the
    /// suggestion stays inside the folder the owner is browsing, so a bare level
    /// name does not silently fall back to the project root. The scene toolbar
    /// keeps an empty field so its existing type-to-name flow is unchanged; the
    /// owner can still type any project-relative path.</summary>
    private bool OpenSceneCreationPanel(bool prefill)
    {
        if (_project is null) return false;
        _sceneCreationFollowsContents = prefill;
        _sceneCreationOrigin = _activeView;
        _sceneCreationReturnFocus = _activeView == "assets" ? "contents-create-level" : "new-scene";
        _sceneCreationFolder = prefill ? _contentsFolder : null;
        if (prefill) SuggestSceneCreationPath("new_scene.tscn");
        else { _sceneCreationSuggestionFile = ""; _sceneCreationSuggestedPath = null; }
        Select("scene-create-type").SelectedIndex = 0;
        SceneCreateNotice("");
        _showSceneCreation = true;
        Present();
        FocusSceneCreatePath();
        Label("status", HasDirtySource
            ? "Save the current source before creating a scene."
            : "Choose the new scene's name, folder, dimensionality and lighting, then create it.");
        return true;
    }

    /// <summary>Reveal the level creator from Contents with the browsed folder as
    /// its destination. The Add dialog's level rows and the contextual Contents
    /// row share this, so reopening never falls back to the project root while
    /// the owner is looking at a folder.</summary>
    private void OpenSceneCreationFromContents(string file, int templateIndex, string returnFocus = "contents-create-level")
    {
        _sceneCreationFollowsContents = true;
        _sceneCreationOrigin = "assets";
        _sceneCreationReturnFocus = returnFocus;
        _sceneCreationFolder = _contentsFolder;
        Select("scene-create-type").SelectedIndex = templateIndex;
        SceneCreateNotice("");
        SuggestSceneCreationPath(file);
        _showSceneCreation = true; _showContentsCreate = false;
        Present();
        FocusSceneCreatePath();
    }

    /// <summary>Suggest a level path inside the dialog's current folder. Only the
    /// dialog's own earlier suggestion (or a blank field) is replaced; a path the
    /// owner typed is never overwritten by browsing another folder.</summary>
    private void SuggestSceneCreationPath(string file)
    {
        var input = Input("scene-create-path");
        var folder = _sceneCreationFolder is { Length: > 0 } current ? current.TrimEnd('/') + "/" : "";
        var suggestion = folder + file;
        var previous = _sceneCreationSuggestedPath;
        _sceneCreationSuggestionFile = file;
        _sceneCreationSuggestedPath = suggestion;
        if (string.IsNullOrWhiteSpace(input.Text) || string.Equals(input.Text, previous, StringComparison.Ordinal))
            input.Text = suggestion;
    }

    /// <summary>The destination follows the Contents folder while the dialog it
    /// opened is visible, so its location line never disagrees with the browser.
    /// A folder the owner selected before opening is captured by the open route;
    /// a later selection updates the still-open dialog instead of leaving it stale.</summary>
    private void FollowContentsFolder()
    {
        if (!_showSceneCreation || !_sceneCreationFollowsContents) return;
        var folder = _contentsFolder;
        if (string.Equals(_sceneCreationFolder, folder, StringComparison.Ordinal)) return;
        _sceneCreationFolder = folder;
        if (_sceneCreationSuggestionFile.Length > 0) SuggestSceneCreationPath(_sceneCreationSuggestionFile);
    }

    /// <summary>Forget the Contents destination when the dialog is dismissed, so
    /// a later Scene-toolbar open never silently inherits a browsed folder.</summary>
    private void ForgetContentsDestination()
    {
        _sceneCreationFollowsContents = false;
        _sceneCreationSuggestionFile = "";
        _sceneCreationSuggestedPath = null;
        _sceneCreationOrigin = "";
        _sceneCreationReturnFocus = "new-scene";
    }

    private void PresentSceneCreation()
    {
        FollowContentsFolder();
        _bindings.Set("Games.SceneCreation", _project is not null && !IsPreview
            && (_showSceneCreation
                || (_activeView == "scene" && !_project.Files.Any(file => file.Kind == GodotFileKind.Scene))));
        // The project card's Create level action belongs to the open project, not
        // to the temporary dialog. It must stay visible after another destination
        // dismissed the dialog, so the owner can start a level from Projects.
        _bindings.Set("Games.CanCreateLevel", _project is not null && !IsPreview && !_loadingProject && !_retiring);
        _bindings.Set("Games.NewSceneForm", _showSceneCreation);
        if (_sceneCreationRoot != _project?.Root)
        {
            _sceneCreationRoot = _project?.Root;
            _sceneCreationFolder = null;
            ForgetContentsDestination();
            Input("scene-create-path").Text = "";
            Select("scene-create-type").SelectedIndex = 0;
            Select("scene-create-lighting").SelectedIndex = 0;
        }
        var ready = _initialized && !_busy && !_loadingProject && !_retiring && !_disposed
            && !IsPreview && _project is not null && _workspace is IGodotProjectFileOperations;
        Enabled("scene-create-path", ready); Input("scene-create-path").IsReadOnly = !ready;
        Enabled("scene-create-type", ready);
        Enabled("scene-create-lighting", ready);
        Enabled("create-scene", ready && !HasDirtySource);
        Label("scene-create-project", _project is null ? "Open a game project to create its first scene."
            : "Save in " + _project.Name + " · "
                + (_sceneCreationFolder is { Length: > 0 } folder ? folder : "Project root"));
        Label("scene-create-help", HasDirtySource ? "Save the current draft before creating another scene."
            : "Use a .tscn path, or a bare scene name to save in "
                + (_sceneCreationFolder is { Length: > 0 } ? "the current Contents folder" : "the project root")
                + "; a bare name gains .tscn. Creates and opens one scene; the project's main scene setting stays as authored.");
    }

    /// <summary>One refusal or confirmation line inside the Create level panel, so
    /// a rejected path is visible at the panel instead of only in the page
    /// status bar. The line has a stable height so toggling it cannot move the
    /// panel's buttons under the pointer.</summary>
    private void SceneCreateNotice(string message) => Label("scene-create-notice", message);

    private void FocusSceneCreatePath()
    {
        var projectRoot = _project?.Root;
        FocusWhenAvailable("scene-create-path", () => _showSceneCreation
            && projectRoot is not null && string.Equals(_project?.Root, projectRoot, StringComparison.Ordinal));
    }

    // Capture before authorization and renderer shutdown can yield. A delayed action
    // must never combine a previous project's typed path with a newly opened root.
    private SceneCreationRequest CaptureSceneCreation() => new(_project, _source, _sourceRevision,
        Input("scene-create-path").Text ?? "", _sceneCreationFolder, Select("scene-create-type").SelectedItem as SceneTemplate, IsPreview,
        LevelLightingChoice(Select("scene-create-lighting").SelectedItem as string));

    private static GodotLevelLightingStyle LevelLightingChoice(string? label) =>
        label == "Lit" ? GodotLevelLightingStyle.Lit : GodotLevelLightingStyle.InWorld;

    private static string SceneTemplateText(SceneTemplate template, GodotLevelLightingStyle lighting) =>
        template.Text + GodotLevelStyle.LevelProperty + " = true\n" + GodotLevelStyle.LightingProperty + " = \""
        + GodotLevelStyle.Value(lighting) + "\"\n";

    private void DemandSceneCreationContext(GodotProjectSnapshot project, GodotSourceSnapshot? source, long revision)
    {
        if (_disposed || _retiring || !ReferenceEquals(_project, project) || !ReferenceEquals(_source, source))
            throw new InvalidOperationException("The project or source changed while the scene operation was pending. The current source was retained; retry in the intended project.");
        DemandUnchangedSource(revision); DemandSaved();
    }

    private async Task CreateSceneAsync(SceneCreationRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (request.FromPreview || IsPreview) throw new InvalidOperationException("Return to scene authoring before creating a scene.");
        var project = request.Project ?? throw new InvalidOperationException("Open a game project before creating a scene.");
        DemandSceneCreationContext(project, request.Source, request.Revision);
        var typed = request.Path.Trim();
        if (typed.Length == 0) throw new InvalidDataException("Enter a level name or a .tscn path inside the open project.");
        // A bare level name is a level name, not a refused extensionless file.
        var bare = Path.GetExtension(typed).Length == 0 && !typed.EndsWith('/');
        var named = bare ? typed + ".tscn" : typed;
        // A bare name typed after opening the dialog from Contents belongs to the
        // folder being browsed; the suggestion prefilled that folder, and replacing
        // it with another bare name must not silently create at the project root.
        // An explicit project-relative path stays exactly where the owner typed it.
        if (bare && !typed.Contains('/') && !typed.Contains('\\')
            && request.Folder is { Length: > 0 } folder)
            named = folder.TrimEnd('/') + "/" + named;
        var relative = GodotDiagnostics.SafeProjectRelativePath(named)
            ?? throw new InvalidDataException("Enter a safe relative .tscn path inside the open project.");
        if (!relative.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A new level path must end in .tscn. Enter a level name or a .tscn path.");
        var template = request.Template is { } selected && SceneTemplates.Contains(selected) ? selected
            : throw new InvalidOperationException("Choose a 2D, UI or 3D scene root.");
        // A Lit level depends on the trusted runtime to honour its saved style in
        // play and export. Install it before creating the level so the file is not
        // published with a lighting choice that would silently do nothing.
        if (request.Lighting == GodotLevelLightingStyle.Lit)
            await EnsureLevelRuntimeAsync(project.Root, token);
        var text = SceneTemplateText(template, request.Lighting);

        // The existing service owns path/link validation, existing-parent checks,
        // complete file publication and its final non-overwriting destination check.
        var created = await FileOperations().CreateSourceAsync(project.Root, relative, text, token);
        try
        {
            token.ThrowIfCancellationRequested();
            DemandSceneCreationContext(project, request.Source, request.Revision);
            if (created.RelativePath != relative || created.Text != text)
                throw new InvalidDataException("The file provider returned a different scene than the requested creation.");
            var refreshed = await _workspace.OpenAsync(project.Root, token);
            token.ThrowIfCancellationRequested();
            DemandSceneCreationContext(project, request.Source, request.Revision);
            if (refreshed.Root != project.Root || !refreshed.Files.Any(file => file.RelativePath == relative
                    && file.Kind == GodotFileKind.Scene && file.CanEdit))
                throw new InvalidDataException("The refreshed project could not admit the created scene into its editable file listing.");
            _project = refreshed; PresentFiles();
            // The new level is now the project item the owner just created. Select
            // it in Contents before opening its own tab, so the grid, details and
            // Open action in Manage Game agree with the level document that opens.
            SetContentsSelection(relative);
            RememberSceneLevel(_project, relative, text);
            // A created level opens as its own project-bound document tab. The
            // file is already published on disk; this tab keeps Contents.
            if (TryOpenLevelDocument(relative))
            {
                if (Input("scene-create-path").Text == request.Path) Input("scene-create-path").Text = "";
                SceneCreateNotice("");
                _showSceneCreation = false;
                ForgetContentsDestination();
                RestoreSceneCreationFocus();
                return;
            }
            await OpenSourceAsync(relative, token, expectedCreatedSource: created);
            var admitted = _source;
            if (admitted is null || admitted.RelativePath != relative || admitted.Sha256 != created.Sha256)
                throw new InvalidOperationException("The selected source changed before the created scene's editor could open.");
            void ValidateAdmission()
            {
                token.ThrowIfCancellationRequested();
                DemandSceneCreationContext(refreshed, admitted, request.Revision);
            }
            ValidateAdmission();
            await ShowSceneViewAsync(template.View, token, validateContext: ValidateAdmission);
            if (Input("scene-create-path").Text == request.Path) Input("scene-create-path").Text = "";
            SceneCreateNotice("");
            Label("status", "Created and opened " + relative + ". Lighting: " + GodotLevelStyle.Label(request.Lighting)
                + ". Add scene objects, then save your changes explicitly.");
            _showSceneCreation = false;
            ForgetContentsDestination();
            RestoreSceneCreationFocus();
        }
        catch (Exception error)
        {
            // Creation is already durable. Do not delete the new file or imply it
            // was rolled back when admission, preferences or a context check fails.
            throw new InvalidOperationException("Created " + relative + " in " + project.Root
                + ", but could not finish opening it. " + error.Message, error);
        }
    }
}
