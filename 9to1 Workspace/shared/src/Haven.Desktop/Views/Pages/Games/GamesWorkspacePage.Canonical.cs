using System.Text.Json;
using Avalonia.Controls;
using Haven.Application.Games;
using Haven.Infrastructure.Games;

namespace Haven.Desktop.Views.Pages.Games;

/// <summary>Projects view support for the engine-independent canonical UE6 project
/// format and GFA staging. Creating, adding an entity, attaching C# source and
/// staging are real file operations on the disposable project. No UE6 editor,
/// rendering, C# runtime execution or Play is claimed here.</summary>
internal sealed partial class GamesWorkspacePage
{
    private readonly IGamesCanonicalProjectStore _canonicalStore = new GamesCanonicalProjectStore();
    private string? _canonicalProjectRoot;
    private GamesCanonicalProject? _canonicalProject;
    private GamesCanonicalStageDocument? _canonicalStage;
    private string _canonicalNotice = "";
    private int _canonicalEntityCount;
    private int _canonicalComponentCount;

    private void MountCanonicalControls()
    {
        // CUI Text elements are plain text until mounted as the control the
        // presenter updates; without these the panel throws KeyNotFoundException.
        foreach (var key in new[] { "canonical-name", "canonical-path", "canonical-scenes", "canonical-stage", "canonical-notice" })
            Mount(key, new TextBlock());
        foreach (var (key, action) in new[]
        {
            ("canonical-add-entity", "add-entity"),
            ("canonical-attach", "attach-csharp"),
            ("canonical-stage-again", "stage"),
            ("canonical-close", "close")
        })
        {
            var button = new Button();
            Mount(key, button);
            button.Click += async (_, _) =>
            {
                if (action == "close") CloseCanonicalProject();
                else await ActCanonicalAsync(action);
            };
        }
    }

    private void CloseCanonicalProject()
    {
        if (_canonicalProjectRoot is null) return;
        var root = _canonicalProjectRoot;
        _canonicalProjectRoot = null;
        _canonicalProject = null;
        _canonicalStage = null;
        _canonicalNotice = "";
        _canonicalEntityCount = 0;
        _canonicalComponentCount = 0;
        Present();
        Label("status", "Closed the canonical UE6 project panel. Its files remain in " + root + "; no editor was opened.");
    }

    private async Task<GamesCanonicalProject> CreateCanonicalProjectFromDialogAsync(NewProjectRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var name = ValidateNewProjectName(request.Name);
        if (request.View is not ("2d" or "3d"))
            throw new InvalidDataException("Choose a 2D or 3D main scene for the canonical UE6 project.");
        var parent = ResolveNewProjectParent(request.Parent);
        var project = await _canonicalStore.CreateAsync(parent, name, request.View,
            GameEngineFoundation.PinnedUe6Revision, token);
        var root = Path.Combine(parent, name);
        var stage = await _canonicalStore.StageAsync(root, token);
        _canonicalProjectRoot = root;
        _canonicalProject = project;
        _canonicalStage = stage;
        _canonicalEntityCount = 1;
        _canonicalComponentCount = 0;
        _canonicalNotice = "Created the canonical .9to1game project and staged " + stage.Map.Length +
            " items. No UE6 editor binary is built, so the project cannot open in the editor or Play yet.";
        _showNewProject = false;
        Input("new-project-name").Text = "";
        _activeView = "projects";
        Present();
        Label("status", "Created the UE6 canonical project " + name + " in " + root +
            ". It is staged as derived data only; no editor opened and Play is unavailable.");
        return project;
    }

    private async Task ActCanonicalAsync(string action)
    {
        if (_busy || _retiring || _disposed || _canonicalProjectRoot is null || _action is { IsCompleted: false }) return;
        var root = _canonicalProjectRoot;
        var token = _lifetime.Token;
        _busy = true;
        Present();
        try
        {
            var project = await _canonicalStore.OpenProjectAsync(root, token);
            if (project.MainScene is null)
                throw new GamesCanonicalException("This canonical project has no main scene.");
            var sceneRef = project.Scenes.FirstOrDefault(scene => scene.Id == project.MainScene)
                ?? throw new GamesCanonicalException("The main scene is missing from this project.");
            if (action == "add-entity")
            {
                var scene = await _canonicalStore.OpenSceneAsync(root, sceneRef.Path, token);
                var index = scene.Entities.Length + 1;
                var name = "Entity " + index;
                while (scene.Entities.Any(entity => string.Equals(entity.Name, name, StringComparison.OrdinalIgnoreCase)))
                    name = "Entity " + (++index);
                var entity = await _canonicalStore.AddEntityAsync(root, sceneRef.Path, name, null, token);
                _canonicalNotice = "Added entity " + entity.Name + " to " + sceneRef.Name + ".";
            }
            else if (action == "attach-csharp")
            {
                var scene = await _canonicalStore.OpenSceneAsync(root, sceneRef.Path, token);
                var entity = scene.Entities.FirstOrDefault(item => string.Equals(item.Name, "Player", StringComparison.Ordinal))
                    ?? scene.Entities[0];
                var index = 1;
                var name = "Spinner";
                while (entity.Components.Any(component => string.Equals(component.Name, name, StringComparison.OrdinalIgnoreCase)))
                    name = "Spinner" + (++index);
                var script = "scripts/" + name + ".cs";
                var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
                {
                    ["RotationSpeedDegreesPerSecond"] = JsonSerializer.SerializeToElement(180),
                    ["Label"] = JsonSerializer.SerializeToElement("Orbit"),
                    ["Enabled"] = JsonSerializer.SerializeToElement(true)
                };
                var component = await _canonicalStore.AttachCsharpComponentAsync(root, sceneRef.Path, entity.Id,
                    name, script, properties, token);
                _canonicalNotice = "Attached C# component " + component.Name + " to " + entity.Name + " (" + script +
                    "). The source is saved as canonical data; no C# host compiled or executed it.";
            }
            else if (action == "stage")
            {
                _canonicalNotice = "Regenerated the derived GFA staging from canonical files.";
            }
            _canonicalStage = await _canonicalStore.StageAsync(root, token);
            _canonicalNotice += " Staged " + _canonicalStage.Map.Length + " items; materialized=false (no engine object).";
            await RefreshCanonicalAsync(root, token);
            Label("status", _canonicalNotice);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or GamesCanonicalException
            or UnauthorizedAccessException or OperationCanceledException)
        {
            _canonicalNotice = error.Message;
            Label("status", error.Message);
        }
        finally
        {
            _busy = false;
            Present();
        }
    }

    private async Task RefreshCanonicalAsync(string root, CancellationToken token)
    {
        var project = await _canonicalStore.OpenProjectAsync(root, token);
        var entities = 0;
        var components = 0;
        foreach (var sceneRef in project.Scenes)
        {
            var scene = await _canonicalStore.OpenSceneAsync(root, sceneRef.Path, token);
            entities += scene.Entities.Length;
            components += scene.Entities.Sum(item => item.Components.Length);
        }
        _canonicalProject = project;
        _canonicalEntityCount = entities;
        _canonicalComponentCount = components;
    }

    private void PresentCanonical()
    {
        var open = _canonicalProjectRoot is not null && _canonicalProject is not null;
        _bindings.Set("Games.CanonicalProject", open);
        if (!open) return;
        var project = _canonicalProject!;
        Label("canonical-name", project.Name + " · " + project.Id);
        Label("canonical-path", _canonicalProjectRoot!);
        Label("canonical-scenes", "Scenes " + project.Scenes.Length + " (" +
            string.Join(", ", project.Scenes.Select(scene => scene.Name + " · " + scene.Dimension)) +
            ") · entities " + _canonicalEntityCount + " · C# components " + _canonicalComponentCount);
        Label("canonical-stage", _canonicalStage is { } stage
            ? "Staging " + stage.Map.Length + " items · digest " + ShortDigest(stage.CanonicalDigest) +
              " · materialized false · no UE6 editor object exists"
            : "Staging has not been written.");
        Label("canonical-notice", _canonicalNotice);
        var ready = _initialized && !_busy && !_retiring && !_disposed;
        Enabled("canonical-add-entity", ready);
        Enabled("canonical-attach", ready);
        Enabled("canonical-stage-again", ready);
        Enabled("canonical-close", ready);
    }

    private static string ShortDigest(string digest) => digest.Length > 12 ? digest[..12] : digest;
}
