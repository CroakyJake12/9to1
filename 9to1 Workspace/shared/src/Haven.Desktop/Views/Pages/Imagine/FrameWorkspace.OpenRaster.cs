#if !ANDROID
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Create;

namespace Haven.Desktop.Views.Pages.Imagine;

internal sealed partial class FrameWorkspace
{
    private async Task OpenStackAsync(CancellationToken token)
    {
        var picker = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (picker?.CanOpen != true) throw new InvalidOperationException("No image picker is available.");
        var files = await picker.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open a layered copy as a new project",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("OpenRaster") { Patterns = ["*.ora"] }]
        });
        if (files.Count == 0) return;
        using var selected = files[0];
        if (selected.TryGetLocalPath() is not { } path || !path.EndsWith(".ora", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a local .ora file.");
        await DemandAsync(token);
        Status("Checking layers…");
        var stack = await Task.Run(() => FrameOpenRaster.Open(path, token), token);
        var initial = ImagineProjectSession.CreateProject(Path.GetFileNameWithoutExtension(path), stack.Width, stack.Height);
        var session = new ImagineProjectSession(initial with { CanvasWidth = stack.Width, CanvasHeight = stack.Height });
        await DemandAsync(token);
        CheckFolder(initial.Id);
        var scratch = Directory.CreateTempSubdirectory("9to1-frame-");
        try
        {
            foreach (var layer in stack.Layers)
            {
                await DemandAsync(token);
                Status($"Adding layer {session.Project.Objects.Length + 1} of {stack.Layers.Count}…");
                var file = Path.Combine(scratch.FullName, Guid.NewGuid().ToString("N") + ".png");
                var owned = false;
                try
                {
                    await using (var stream = SelectedLocalOutput.CreatePrivate(file))
                    {
                        owned = true;
                        await stream.WriteAsync(layer.Png, token);
                    }
                    var asset = await _projects.ImportAssetAsync(initial.Id, file, ImagineMediaKind.Image, token);
                    session.AddImportedAsset(asset with
                    {
                        Name = layer.Name, OriginalSourcePath = "",
                        MetadataJson = "{\"source\":\"frame-image\",\"extension\":\".png\",\"container\":\"ora\"}"
                    });
                    var obj = session.Project.Objects[^1];
                    session.EditFrameLayer(obj.Id, layer.Name, layer.Bounds, layer.Properties, obj.Fill, obj.Text);
                    if (!layer.Visible) session.ToggleObjectVisibility(obj.Id);
                    if (layer.Locked) session.ToggleObjectLock(obj.Id);
                }
                finally { if (owned) File.Delete(file); }
            }
        }
        finally { scratch.Delete(); }

        var project = session.Project;
        var png = await Task.Run(async () =>
        {
            await VerifyAsync(project, token);
            return ImagineRasterExporter.Png(project, token);
        }, token);
        await DemandAsync(token);
        await _projects.SaveAsync(project, token);
        using var input = new MemoryStream(png, false);
        ReplaceArtwork(png, new Avalonia.Media.Imaging.Bitmap(input));
        _session = new(project);
        _saved = project.UpdatedAt;
        _fit = true;
        _origin = selected.Name;
        _panel = "edit";
        Set("prompt", ""); Set("seed", ""); Set("caption", "");
        Status($"Opened {stack.Layers.Count} raster layers in a new Frame project.");
    }
}
#endif
