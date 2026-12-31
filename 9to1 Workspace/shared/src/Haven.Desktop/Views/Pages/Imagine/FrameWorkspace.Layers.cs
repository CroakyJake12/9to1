#if !ANDROID
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Haven.Application;
using Haven.Core;
using SkiaSharp;

namespace Haven.Desktop.Views.Pages.Imagine;

internal sealed partial class FrameWorkspace
{
    private bool _preview;
    private byte[]? _accepted;
    private CancellationTokenSource? _previewJob;
    private Task _previewRender = Task.CompletedTask;

    private ImagineEditableObject? _inspecting;
    private ImagineEditableObject? Selected => Project is { Selection.Kind: ImagineSelectionKind.Object } project
        ? project.Objects.SingleOrDefault(item => item.Id == project.Selection.TargetId) : null;

    private void QueuePreview()
    {
        if (!_active || _busy || _disposed || _panel != "edit" || _inspecting is not { IsLocked: false } ||
            Project is not { } project || _png is null) return;
        if (!_preview) _accepted = _png;
        _preview = true;
        Set("draft", true);
        Set("notPreviewing", false);
        Status("Editing layer. Apply to save or press Escape to discard.");
        _previewJob?.Cancel();
        var job = new CancellationTokenSource();
        _previewJob = job;
        _previewRender = PreviewAsync(project, job, _previewRender);
    }

    private async Task PreviewAsync(ImagineProject project, CancellationTokenSource job, Task prior)
    {
        try
        {
            await prior;
            await Task.Delay(180, job.Token);
            if (!_active || _busy || !_preview || !ReferenceEquals(project, Project)) return;
            await _run(async () =>
            {
                try
                {
                    job.Token.ThrowIfCancellationRequested();
                    var draft = new ImagineProjectSession(project);
                    ApplyProperties(draft);
                    await DisplayAsync(draft.Project, job.Token);
                }
                catch (OperationCanceledException) when (job.IsCancellationRequested) { }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    if (!job.IsCancellationRequested) Status(error is ArgumentException or InvalidDataException ? error.Message :
                        "Preview unavailable. Check the layer values or discard the edit.");
                }
            });
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!_disposed && !job.IsCancellationRequested) Status("Check this project’s permissions and try again.");
        }
        finally
        {
            if (ReferenceEquals(_previewJob, job)) _previewJob = null;
            job.Dispose();
        }
    }

    private void RestoreArtwork(byte[]? image)
    {
        if (image is not null && !ReferenceEquals(image, _png))
        {
            using var stream = new MemoryStream(image, false);
            ReplaceArtwork(image, new Avalonia.Media.Imaging.Bitmap(stream));
        }
        _preview = false;
        _accepted = null;
        _inspecting = null;
    }

    private void Properties()
    {
        var item = Selected;
        Set("draft", _preview);
        Set("selectedLayer", item is not null);
        Set("editable", item is { IsLocked: false });
        Set("notPreviewing", !_preview && !_busy);
        if (item is null) { _inspecting = null; return; }
        Set("lockLabel", item.IsLocked ? "Unlock" : "Lock");
        Set("higher", Project!.Objects.Any(other => other.ZIndex > item.ZIndex));
        Set("lower", Project!.Objects.Any(other => other.ZIndex < item.ZIndex));
        Set("textLayer", item.Kind == ImagineObjectKind.Text);
        Set("canFill", item.Kind != ImagineObjectKind.Image);
        if (ReferenceEquals(_inspecting, item)) return;
        _inspecting = null;
        var appearance = FrameLayerProperties.Read(item);
        var bounds = item.Transform;
        Set("layerName", item.Name);
        Set("layerText", item.Text ?? "");
        Set("fill", item.Fill);
        Set("alpha", appearance.Opacity.ToString(CultureInfo.InvariantCulture));
        Set("fontSize", appearance.TextSize.ToString(CultureInfo.InvariantCulture));
        Set("blend", (int)appearance.Blend);
        Set("mask", (int)appearance.Mask);
        Set("x", bounds.X.ToString(CultureInfo.InvariantCulture));
        Set("y", bounds.Y.ToString(CultureInfo.InvariantCulture));
        Set("w", bounds.Width.ToString(CultureInfo.InvariantCulture));
        Set("h", bounds.Height.ToString(CultureInfo.InvariantCulture));
        Set("angle", bounds.RotationDegrees.ToString(CultureInfo.InvariantCulture));
        _inspecting = item;
    }

    private void ApplyProperties(ImagineProjectSession session)
    {
        double Value(string field) => double.TryParse(Field(field), NumberStyles.Float,
            CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n :
            throw new ArgumentException(field switch
            {
                "x" or "y" => "Enter a number for the " + field.ToUpperInvariant() + " position.",
                "w" => "Enter a width in pixels.",
                "h" => "Enter a height in pixels.",
                _ => "Enter a rotation in degrees."
            });
        int Whole(string field) => int.TryParse(Field(field), NumberStyles.None,
            CultureInfo.InvariantCulture, out var n) ? n :
            throw new ArgumentException(field == "alpha" ? "Enter a whole percentage from 0 to 100 for opacity."
                : "Enter a whole text size from 6 to 512 pixels.");
        if (_inspecting is not { } layer || _vm.Get("blend") is not int blend || _vm.Get("mask") is not int mask)
            throw new InvalidOperationException("Select a layer, blend mode and mask.");
        session.EditFrameLayer(layer.Id, Field("layerName"),
            new(Value("x"), Value("y"), Value("w"), Value("h"), Value("angle")),
            new(Whole("alpha"), (FrameBlend)blend, (FrameMask)mask, Whole("fontSize")),
            Field("fill"), Field("layerText"));
    }

    private async Task ImportImageAsync(CancellationToken token)
    {
        var picker = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (picker?.CanOpen != true) throw new InvalidOperationException("No image picker is available.");
        var files = await picker.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Project is null ? "Create from image" : "Add image layer",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("PNG or JPEG") { Patterns = ["*.png", "*.jpg", "*.jpeg"] }]
        });
        if (files.Count == 0) return;
        using var file = files[0];
        if (file.TryGetLocalPath() is not { } path)
            throw new ArgumentException("Select a local PNG or JPEG image.");
        await DemandAsync(token);
        var (width, height) = await Task.Run(() => Inspect(path), token);
        var project = Project ?? ImagineProjectSession.CreateProject(Path.GetFileNameWithoutExtension(path), width, height)
            with { CanvasWidth = width, CanvasHeight = height };
        if (project.Assets.Length >= 16) throw new InvalidOperationException("Use up to 16 source images per project.");
        CheckFolder(project.Id);
        var asset = await _projects.ImportAssetAsync(project.Id, path, ImagineMediaKind.Image, token);
        var metadata = JsonNode.Parse(asset.MetadataJson)!.AsObject();
        metadata["source"] = "frame-image";
        asset = asset with { MetadataJson = metadata.ToJsonString() };
        await DemandAsync(token);
        if (_session is null)
        {
            var initial = new ImagineProjectSession(project);
            initial.AddImportedAsset(asset);
            var layer = initial.Project.Objects.Single();
            var full = initial.Project with { Objects = [layer with { Transform = new(0, 0, width, height) }] };
            await DisplayAsync(full, token);
            try { await _projects.SaveAsync(full, token); }
            catch { ReplaceArtwork(null, null); throw; }
            _session = new(full);
            _origin = asset.Name;
            _saved = full.UpdatedAt;
        }
        else await ChangeLayerAsync("frame.imported", asset, token);
        _panel = "edit";
        Status("Image added. The original file is unchanged.");
    }

    private static (int Width, int Height) Inspect(string path)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".jpeg" or ".jpg") ||
            new FileInfo(path) is not { Exists: true, LinkTarget: null, Length: > 0 and < 16777216 })
            throw new InvalidDataException("Choose an unlinked PNG or JPEG under 16 MiB.");
        using var codec = SKCodec.Create(path);
        if (codec is null || codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg) ||
            codec.Info.Width is < 1 or > 8192 || codec.Info.Height is < 1 or > 8192 ||
            (long)codec.Info.Width * codec.Info.Height > 16_777_216)
            throw new InvalidDataException("Choose a PNG or JPEG up to 16 megapixels and 8192 pixels per side.");
        return (codec.Info.Width, codec.Info.Height);
    }

    private string CheckFolder(Guid projectId)
    {
        var root = Path.Combine(_paths.DataDirectory, "Imagine", "Assets", projectId.ToString("N"));
        for (var dir = new DirectoryInfo(root); dir is not null; dir = dir.Parent)
            if (dir.LinkTarget is not null) throw new InvalidDataException("The project folder has moved.");
        return root;
    }

    private async Task VerifyAsync(ImagineProject project, CancellationToken token)
    {
        var root = CheckFolder(project.Id);
        foreach (var asset in project.Assets)
        {
            token.ThrowIfCancellationRequested();
            var path = Path.Combine(root, asset.Id.ToString("N") + Path.GetExtension(asset.ManagedPath));
            if (asset.Kind != ImagineMediaKind.Image || path != asset.ManagedPath)
                throw new InvalidDataException("A source image has moved.");
            Inspect(path);
            await using var file = File.OpenRead(path);
            if (!Convert.ToHexString(await SHA256.HashDataAsync(file, token)).Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("A source image changed. Reopen the project before continuing.");
        }
        if (project.Objects.Any(item => item.Kind == ImagineObjectKind.Image &&
            !project.Assets.Any(asset => asset.Id == item.AssetId)))
            throw new InvalidDataException("A layer is missing its source image.");
    }
}
#endif
