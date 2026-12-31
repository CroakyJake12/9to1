#if !ANDROID
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using CreateSourceAsset = NineToOne.V10.Contracts.CreateSourceAsset;
using Haven.Desktop.Views.Pages.Create;
using Haven.Desktop.Views.Pages.Home;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using Microsoft.Extensions.DependencyInjection;
using Row = System.Collections.Generic.Dictionary<string, object?>;

namespace Haven.Desktop.Views.Pages.Imagine;

internal sealed partial class FrameWorkspace : UserControl, ILocalWorkspaceContent, ICreateBriefSource, ICuiActionDispatcher
{
    private readonly HomeNativeWindowsComposition _home;
    private readonly AuthenticatedResourceActor _actor;
    private readonly WorkspaceAction _run;
    private readonly CreativeBriefHost _brief;
    private readonly IImagineProjectRepository _projects;
    private readonly IAppPaths _paths;
    private readonly HomeNativeApprovalWindowOwner _approvals;
    private readonly DulcheMediaPackages _packages;
    private readonly ImagineGenerationCommand _generate;
    private readonly CuiControlLoader _loader = new(HomeAppsCuiDocument.CreateControlRegistry());
    private readonly CuiViewModel _vm = new();
    private readonly Image _art;
    private Bitmap? _bitmap;
    private byte[]? _png;
    private CancellationTokenSource? _operation;
    private bool _ready, _active, _disposed, _busy, _white = true, _fit = true;
    private string _panel = "compose", _origin = "";
    private ImagineProjectSession? _session;
    private IReadOnlyList<ImagineProject> _recent = [];
    private DateTimeOffset _saved;
    private static PinnedModelPackage Model => DulcheSdxs.Package;
    private ImagineProject? Project => _session?.Project;
    private string Field(string name) => _vm.Get(name)?.ToString()?.Trim() ?? "";
    private void Set(string name, object value) => _vm.Set(name, value);
    private void Status(string text)
    {
        if (_disposed) return;
        Set("status", text); Set("hasStatus", text.Length != 0);
    }

    internal FrameWorkspace(IServiceProvider services, HomeNativeWindowsComposition home, AuthenticatedResourceActor actor,
        WorkspaceAction run, CuiThemePreferenceContext theme,
        CreativeBriefHost brief)
    {
        _home = home; _actor = actor; _run = run;
        _brief = brief;
        _approvals = services.GetRequiredService<HomeNativeApprovalWindowOwner>();
        _projects = services.GetRequiredService<IImagineProjectRepository>();
        _paths = services.GetRequiredService<IAppPaths>();
        _packages = services.GetRequiredService<DulcheMediaPackages>();
        _generate = new(_projects, services.GetRequiredService<DulcheSdxs>());
        _loader.SetSurface("Frame");
        _loader.SetThemePreferenceContext(theme);
        // The viewer starts hidden until content is available. Capture the
        // authored image at creation, before the visual tree is mounted.
        Image? viewer = null;
        _loader.ObserveAuthoredControl<Image>("frame-artwork", image => viewer = image);
        _loader.SetBindingContext(_vm); _loader.SetActionDispatcher(this);
        Set("blends", Enum.GetNames<FrameBlend>());
        Set("masks", new[] { "No mask", "Oval", "Inverted oval" });
        Set("prompt", ""); Set("seed", ""); Set("caption", ""); Status("");
        Adapt(); Present();
        using var resource = GetType().Assembly.GetManifestResourceStream("Haven.Desktop.Frame.cui")
            ?? throw new InvalidDataException("The Frame view is missing.");
        using var reader = new StreamReader(resource);
        var parser = new CuiRichParser();
        var view = _loader.TryLoad(parser.Parse(reader.ReadToEnd(), "Frame.cui"));
        var errors = parser.Diagnostics.Diagnostics.Concat(view.Diagnostics)
            .Where(x => x.Severity == CuiDiagnosticSeverity.Error).ToArray();
        if (view.Root is null || viewer is null || errors.Length != 0)
        {
            foreach (var error in errors.Take(5)) Console.Error.WriteLine("[Frame CUI] " + error);
            _loader.Dispose();
            throw new InvalidDataException("Could not open Frame.");
        }
        _art = viewer;
        _art.ClipToBounds = true;
        _loader.WireBindings(view.Root);
        _vm.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName is "x" or "y" or "w" or "h" or "angle" or "fill" or "alpha" or
                "layerName" or "layerText" or "fontSize" or "blend" or "mask") QueuePreview();
            if (!_busy && change.PropertyName is "prompt" or "seed" or "caption") Status("");
        };
        KeyDown += async (_, key) =>
        {
            if (key.Key != Avalonia.Input.Key.Escape || !_preview || _busy) return;
            key.Handled = true;
            await DispatchAsync("frame.restore", null);
        };
        Content = view.Root;
        SizeChanged += (_, _) => Adapt();
    }

    private void Adapt()
    {
        if (_disposed) return;
        var narrow = Bounds.Width is > 0 and < 750;
        Set("bodyColumns", narrow ? "1fr" : "1fr 367");
        Set("bodyRows", narrow ? "2fr 3fr" : "1fr");
        Set("sideRow", narrow ? 1 : 0);
        Set("sideColumn", narrow ? 0 : 1);
        if (!_fit) Set("imageLimit", Math.Max(Project?.CanvasWidth ?? 512, Project?.CanvasHeight ?? 512) / (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1));
    }

    private void Present()
    {
        if (_disposed) return;
        Properties();
        Set("dimensions", Project is { } doc ? $"{doc.CanvasWidth:0} × {doc.CanvasHeight:0} · RGB" : "");
        Set("canExportLayers", Project is { Objects.Length: > 0 and <= 16 } stack &&
            Math.Round(stack.CanvasWidth) * Math.Round(stack.CanvasHeight) * stack.Objects.Length <= 33_554_432);
        Set("title", Project?.Name ?? "New image");
        Set("idle", !_busy);
        Set("ready", _ready); Set("needsFiles", !_ready);
        Set("cancellable", _operation is not null && !_operation.IsCancellationRequested);
        Set("availability", _ready ? "Installed · 512 × 512 · Local" :
            "Local image model · Download required");
        Set("composing", _panel == "compose"); Set("editing", _panel == "edit");
        Set("gallery", _panel == "gallery"); Set("noRecent", _recent.Count == 0);
        Set("canUndo", _session?.CanUndo == true); Set("canRedo", _session?.CanRedo == true);
        Set("empty", _bitmap is null); Set("hasImage", _bitmap is not null);
        Set("fit", _fit); Set("actual", !_fit); Set("origin", _origin);
        Set("imageLimit", _fit ? 16384d : Math.Max(Project?.CanvasWidth ?? 512, Project?.CanvasHeight ?? 512) / (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1));
        Set("ink", _white ? "White text" : "Black text");
        Set("recentImages", _recent.Select(item => new Row
        {
            ["id"] = item.Id, ["title"] = item.Name, ["selected"] = Project?.Id == item.Id,
            ["detail"] = item.UpdatedAt.ToLocalTime().ToString("d MMM yyyy · HH:mm:ss")
        }).ToArray());
        Set("layers", Project?.Objects.OrderByDescending(o => o.ZIndex).Select(layer => new Row
        {
            ["id"] = layer.Id, ["title"] = layer.Name,
            ["selected"] = Project.Selection.TargetId == layer.Id, ["visibility"] = layer.IsVisible ? "Hide" : "Show"
        }).ToArray() ?? []);
    }

    public async Task ActivateAsync(CancellationToken token)
    {
        _active = true;
        await ObserveAsync(async () =>
        {
            await LoadRecentAsync(token);
            if (_session is null && _recent.FirstOrDefault() is { } latest) await OpenAsync(latest, token);
            if (_packages.Present(Model))
            {
                Status("Verifying local model…");
                _ready = await Task.Run(() => _packages.VerifyAsync(Model, token), token);
                Status(_ready ? "" : "The stored files could not be verified. Review the model before generating.");
            }
        });
    }

    private async Task DemandAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!_active || await _home.Profiles.GetCurrentAsync(token) != _actor) throw new UnauthorizedAccessException();
        token.ThrowIfCancellationRequested();
    }

    private async Task ObserveAsync(Func<Task> action)
    {
        if (_busy || !_active) return;
        _busy = true;
        try { Present(); await action(); }
        catch (OperationCanceledException) { Status("Cancelled. Your saved projects are unchanged."); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Status(error switch
            {
                UnauthorizedAccessException => "Check this profile’s permissions and reopen Frame.",
                HuggingFaceModelException or InvalidDataException or ArgumentException or InvalidOperationException => error.Message,
                Microsoft.ML.OnnxRuntime.OnnxRuntimeException => "Dulche couldn’t run the image model on this CPU.",
                IOException => "Couldn’t read or write the project. Check storage and permissions.",
                _ => "Frame couldn’t complete this action. Your previous image is still available."
            });
            Console.Error.WriteLine("[Frame action] " + error.GetType().Name);
        }
        finally { _busy = false; Present(); _brief.ProjectChanged(this); }
    }

    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        if (!_active) return ValueTask.CompletedTask;
        if (command == "frame.cancel")
        {
            if (_operation is { } running) { Status("Stopping…"); running.Cancel(); Present(); }
            return ValueTask.CompletedTask;
        }
        if (_busy) return ValueTask.CompletedTask;
        if (command == "frame.brief") return CreativeBrief.Open(this, _run, _brief, Status, token);
        return new(_run(() => ObserveAsync(async () =>
        {
            await DemandAsync(token);
            Status("");
            if (_preview && command is not ("frame.apply" or "frame.restore"))
            { Status("Apply or discard the preview first."); return; }
            switch (command)
            {
                case "frame.import": await ImportImageAsync(token); break;
                case "frame.restore":
                    _previewJob?.Cancel();
                    await _previewRender;
                    RestoreArtwork(_accepted);
                    break;
                case "frame.apply":
                    _previewJob?.Cancel();
                    await _previewRender;
                    await ChangeLayerAsync(command, parameter, token);
                    break;
                case "frame.install" or "frame.generate": await GenerateOrInstallAsync(command == "frame.install", token); break;
                case "frame.new":
                    _fit = true;
                    _session = null; _origin = ""; Set("prompt", ""); Set("seed", ""); Set("caption", "");
                    ReplaceArtwork(null, null); _panel = "compose"; break;
                case "frame.compose": _panel = "compose"; break;
                case "frame.edit" when _session is not null: _panel = "edit"; break;
                case "frame.gallery": await LoadRecentAsync(token); _panel = "gallery"; break;
                case "frame.open" when parameter is Guid id && _recent.Any(p => p.Id == id):
                    await OpenAsync(await _projects.GetAsync(id, token) ?? throw new InvalidDataException("This project is missing."), token);
                    break;
                case "frame.export" or "frame.openStack" or "frame.exportStack":
                    using (var job = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        _operation = job;
                        try
                        {
                            Present();
                            if (command == "frame.openStack") await OpenStackAsync(job.Token);
                            else await ExportAsync(command == "frame.exportStack", job.Token);
                        }
                        finally { _operation = null; }
                    }
                    break;
                case "frame.random": Set("seed", RandomNumberGenerator.GetInt32(int.MaxValue).ToString(CultureInfo.InvariantCulture)); break;
                case "frame.fit" or "frame.zoom": _fit = command == "frame.fit"; break;
                case "frame.colour": _white = !_white; break;
                default: await ChangeLayerAsync(command, parameter, token); break;
            }
        })));
    }

    private async Task GenerateOrInstallAsync(bool install, CancellationToken token)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(token);
        _operation = operation;
        Present();
        void Update(string text)
        {
            if (_active && ReferenceEquals(_operation, operation) && !operation.IsCancellationRequested) Status(text);
        }
        try
        {
            var ct = operation.Token;
            if (install)
            {
                if (_ready || TopLevel.GetTopLevel(this) is not Window window) return;
                var progress = new Progress<HuggingFaceInstallProgress>(x =>
                    Update(x.Phase == HuggingFaceInstallPhase.Importing ? "Verifying the model in Dulche…" :
                        $"Downloading   {x.ReceivedBytes / 1_000_000d:N0} of {x.TotalBytes / 1_000_000d:N0} MB"));
                await _packages.InstallAsync(Model, window, _actor, _home, _approvals, progress, ct);
                _ready = true;
                Status("Model verified. Ready to generate offline.");
                return;
            }
            if (!_ready) throw new InvalidOperationException("Download the local image model first.");
            var prompt = Field("prompt");
            if (prompt.Length == 0) throw new ArgumentException("Describe the image you want.");
            var seed = RandomNumberGenerator.GetInt32(int.MaxValue);
            if (Field("seed") != "" && !int.TryParse(Field("seed"), NumberStyles.None, CultureInfo.InvariantCulture, out seed))
                throw new ArgumentException("Choose a seed between 0 and 2147483647 or leave it blank.");
            var title = string.Join(' ', prompt.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (title.IndexOf(',') is > 5 and <= 50) title = title[..title.IndexOf(',')];
            if (title.Length > 51) title = title[..(char.IsHighSurrogate(title[49]) ? 49 : 50)].TrimEnd() + "…";
            Update("Waiting for Dulche…");
            var request = new ImagineGenerationRequest(prompt, Size: "512x512", Quality: "standard")
                { Seed = seed, Progress = new Progress<string>(Update) };
            var result = await Task.Run(() => _generate.ExecuteAsync(request, title, ct), ct);
            if (!result.Succeeded || result.Project is not { } saved) throw new InvalidOperationException(result.Generation.Status);
            // Commit has finished. Do not turn a late cancel into a claim that
            // an already durable result was lost.
            await DemandAsync(token);
            await OpenAsync(saved, token);
            Set("seed", "");
            await LoadRecentAsync(token);
            Status("Saved on this device. Open Layers to edit the image.");
        }
        finally { _operation = null; }
    }

    private async Task LoadRecentAsync(CancellationToken token)
    {
        var all = await Task.Run(() => _projects.GetRecentAsync(200, token), token);
        _recent = all.Where(Supported).ToArray();
    }

    private static bool Supported(ImagineProject project)
    {
        if (project.Id == Guid.Empty || project.Assets is not [{ Kind: ImagineMediaKind.Image } asset, ..] || project.Assets.Length > 16 ||
            project.Objects is null || project.Tracks is not { Length: 0 } ||
            !double.IsFinite(project.CanvasWidth) || !double.IsFinite(project.CanvasHeight) ||
            project.CanvasWidth is < 1 or > 8192 || project.CanvasHeight is < 1 or > 8192 ||
            project.CanvasWidth * project.CanvasHeight > 16_777_216) return false;
        try
        {
            using var meta = JsonDocument.Parse(asset.MetadataJson);
            return meta.RootElement.ValueKind == JsonValueKind.Object &&
                meta.RootElement.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.String &&
                (source.ValueEquals("generated-image") || source.ValueEquals("frame-image"));
        }
        catch (JsonException) { return false; }
    }

    private async Task OpenAsync(ImagineProject project, CancellationToken token)
    {
        if (!Supported(project)) throw new InvalidDataException("Select a Frame project.");
        var asset = project.Assets[0];
        using var json = JsonDocument.Parse(asset.MetadataJson);
        var generated = json.RootElement.GetProperty("source").ValueEquals("generated-image");
        var prompt = generated ? json.RootElement.GetProperty("prompt").GetString() ?? "" : "";
        var seed = generated ? json.RootElement.GetProperty("seed").GetInt32().ToString(CultureInfo.InvariantCulture) : "";
        await DisplayAsync(project, token);
        _session = new ImagineProjectSession(project);
        _panel = generated ? "compose" : "edit"; _fit = true; _saved = project.UpdatedAt;
        _origin = generated ? "Seed " + seed + " · Local" :
            json.RootElement.TryGetProperty("container", out var container) &&
            container.ValueKind == JsonValueKind.String && container.ValueEquals("ora")
                ? project.Name + ".ora" : asset.Name;
        Set("prompt", prompt); Set("seed", seed); Set("caption", "");
    }

    private async Task DisplayAsync(ImagineProject project, CancellationToken token)
    {
        var png = await Task.Run(async () =>
        {
            await VerifyAsync(project, token);
            return ImagineRasterExporter.Png(project, token);
        }, token);
        await DemandAsync(token);
        using var stream = new MemoryStream(png, false);
        ReplaceArtwork(png, new Bitmap(stream));
    }

    private void ReplaceArtwork(byte[]? png, Bitmap? next)
    {
        var prior = _bitmap;
        _png = png; _bitmap = next; _art.Source = next;
        prior?.Dispose();
    }

    private async Task ChangeLayerAsync(string command, object? parameter, CancellationToken token)
    {
        if (_session is not { } session) return;
        var prior = session.Project;
        if (command == "frame.select" && parameter is Guid select) { session.SelectObject(select); return; }
        var previousImage = _accepted ?? _png;
        session = session.DraftFrameEdit();
        if ((await _projects.GetAsync(prior.Id, token))?.UpdatedAt != _saved)
            throw new InvalidOperationException("This project changed. Reopen it from Recent before editing.");
        try
        {
            switch (command)
            {
                case "frame.imported" when parameter is ImagineMediaAsset asset: session.AddImportedAsset(asset); break;
                case "frame.rectangle": session.AddRectangle(0, 0, prior.CanvasWidth / 2, prior.CanvasHeight / 2); break;
                case "frame.ellipse": session.AddEllipse(0, 0, prior.CanvasWidth / 2, prior.CanvasHeight / 2); break;
                case "frame.lock" when Selected is { } target: session.ToggleObjectLock(target.Id); break;
                case "frame.raise" when Selected is { } up: session.MoveObjectLayer(up.Id, 1); break;
                case "frame.lower" when Selected is { } down: session.MoveObjectLayer(down.Id, -1); break;
                case "frame.duplicate" when Selected is { IsLocked: false }: session.DuplicateSelected(); break;
                case "frame.remove" when Selected is { IsLocked: false }: session.DeleteSelected(); break;
                case "frame.crop" when Selected is { IsLocked: false }:
                    if (!session.CropCanvasToSelection()) throw new ArgumentException("Select a visible layer inside the canvas.");
                    break;
                case "frame.apply": ApplyProperties(session); break;
                case "frame.visibility" when parameter is Guid id: session.ToggleObjectVisibility(id); break;
                case "frame.caption":
                    if (Field("caption").Length is < 1 or > 28) throw new ArgumentException("Use a caption of 1 to 28 characters.");
                    session.AddText(Field("caption"), Math.Min(25, prior.CanvasWidth / 10), Math.Max(0, prior.CanvasHeight - 60), _white ? "#FFFFFF" : "#111111"); break;
                case "frame.rotate": session.RotateSelected(90); break;
                case "frame.undo": session.Undo(); break;
                case "frame.redo": session.Redo(); break;
                default: return;
            }
            if (session.Project == prior)
            {
                RestoreArtwork(previousImage);
                return;
            }
            await DisplayAsync(session.Project, token);
            if ((await _projects.GetAsync(prior.Id, token))?.UpdatedAt != _saved)
                throw new InvalidOperationException("This project changed. Reopen it from Recent before editing.");
            await DemandAsync(token);
            await _projects.SaveAsync(session.Project, token);
            _session = session;
            _preview = false;
            _accepted = null;
            _saved = session.Project.UpdatedAt;
            if (command == "frame.caption") Set("caption", "");
            Status("Layer change saved.");
        }
        catch
        {
            if (ReferenceEquals(prior, session.Project)) throw;
            RestoreArtwork(previousImage);
            throw;
        }
    }

    private async Task ExportAsync(bool layered, CancellationToken token)
    {
        if (_png is not { } image || Project is not { } project) return;
        var picker = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (picker?.CanSave != true) throw new InvalidOperationException("No save picker is available on this device.");
        var extension = layered ? "ora" : "png";
        using var pictures = await picker.TryGetWellKnownFolderAsync(WellKnownFolder.Pictures);
        using var fallback = Directory.Exists(pictures?.TryGetLocalPath()) ? null :
            await picker.TryGetFolderFromPathAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        using var file = await picker.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedStartLocation = fallback ?? pictures,
            Title = layered ? "Export a raster layer copy" : "Export Frame image",
            SuggestedFileName = $"{SelectedLocalOutput.SuggestedStem(project.Name)} copy.{extension}",
            DefaultExtension = extension,
            FileTypeChoices = [new FilePickerFileType(layered ? "OpenRaster" : "PNG image") { Patterns = ["*." + extension] }]
        });
        if (file is null) return;
        var path = file.TryGetLocalPath() ?? throw new ArgumentException("Choose a local destination.");
        await DemandAsync(token);
        using var output = new SelectedLocalOutput(path, extension);
        if ((await _projects.GetAsync(project.Id, token))?.UpdatedAt != _saved)
            throw new InvalidOperationException("Reopen the latest project before exporting.");
        Status("Checking source images…");
        var rendered = await Task.Run(async () =>
        {
            await VerifyAsync(project, token);
            return ImagineRasterExporter.Png(project, token);
        }, token);
        if (!rendered.AsSpan().SequenceEqual(image)) throw new InvalidDataException("Reopen the project to refresh its preview.");
        Status(layered ? "Writing layers…" : "Writing PNG…");
        await DemandAsync(token);
        await using (var stream = output.Open())
        {
            if (layered) await Task.Run(() => FrameOpenRaster.Write(stream, project, rendered, token), token);
            else await stream.WriteAsync(rendered.AsMemory(), token);
            await stream.FlushAsync(token);
        }
        if (layered)
        {
            Status("Checking the layered copy…");
            var restored = await Task.Run(() => FrameOpenRaster.Open(output.Pending, token), token);
            if (restored.Width != Math.Round(project.CanvasWidth) || restored.Height != Math.Round(project.CanvasHeight) ||
                restored.Layers.Count != project.Objects.Length)
                throw new InvalidDataException("The output did not preserve the canvas and layer count.");
            foreach (var (source, copy) in project.Objects.OrderBy(item => item.ZIndex).Zip(restored.Layers))
            {
                var style = FrameLayerProperties.Read(source);
                if (source.Name != copy.Name || source.IsVisible != copy.Visible || source.IsLocked != copy.Locked ||
                    style.Blend != copy.Properties.Blend || style.Opacity != copy.Properties.Opacity)
                    throw new InvalidDataException("The output did not preserve layer properties.");
            }
        }
        await Task.Run(() => VerifyAsync(project, token), token);
        if ((await _projects.GetAsync(project.Id, token))?.UpdatedAt != _saved)
            throw new InvalidOperationException("The project changed during export. Review the current revision.");
        await DemandAsync(token);
        output.Publish(token);
        Status($"{extension.ToUpperInvariant()} · {Math.Round(project.CanvasWidth)} × {Math.Round(project.CanvasHeight)} · {path}");
    }

    CreateWorkspaceTarget? ICreateBriefSource.CaptureBriefTarget()
    {
        if (!_active || _busy || _preview || Project is not { } project) return null;
        return new(project.Id.ToString("N"), _saved.ToString("O", CultureInfo.InvariantCulture), "Frame", project.Name,
            project.Assets.Select(asset => new CreateSourceAsset(asset.Id.ToString("N"), "image", asset.Sha256)).ToArray());
    }

    bool ILocalWorkspaceContent.CanLeave => !_preview && !_busy && _loader.WhenActionsIdleAsync().IsCompletedSuccessfully;
    Task ILocalWorkspaceContent.FinishAsync() => Task.WhenAll(_previewRender, _loader.WhenActionsIdleAsync());
    public void Deactivate() { _active = false; _previewJob?.Cancel(); _operation?.Cancel(); }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Deactivate();
        ReplaceArtwork(null, null);
        _loader.Dispose();
        Content = null;
    }
}
#endif
