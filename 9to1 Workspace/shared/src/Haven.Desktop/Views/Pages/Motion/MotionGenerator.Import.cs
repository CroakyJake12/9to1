#if !ANDROID
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using HavenOS.Apps.Motion;
using SkiaSharp;

namespace Haven.Desktop.Views.Pages.Motion;

internal sealed partial class MotionGenerator
{
    private static readonly int[] ImportRates = [8, 12, 24, 25, 30];
    private MotionMissingFrameException? _missing;

    private async Task<string[]> PickFramesAsync(string title, bool multiple)
    {
        var picker = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (picker?.CanOpen != true) throw new InvalidOperationException("No image picker is available.");
        var files = await picker.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = multiple, Title = title,
            FileTypeFilter = [new FilePickerFileType("PNG frames") { Patterns = ["*.png"] }]
        });
        try
        {
            var paths = files.Select(file => file.TryGetLocalPath() ??
                throw new ArgumentException("Choose local PNG files.")).ToArray();
            if (paths.Length > 144 || multiple && paths.Length == 1)
                throw new ArgumentException("Choose 2–144 frames.");
            if (paths.DistinctBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase).Count() != paths.Length)
                throw new ArgumentException("Use distinct filenames to define the order of the frames.");
            return paths.OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal).ToArray();
        }
        finally { foreach (var file in files) file.Dispose(); }
    }

    private static async Task<(byte[] Png, int Width, int Height)> ReadImageAsync(string path, CancellationToken token)
    {
        if (!path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
            new FileInfo(path) is not { Exists: true, LinkTarget: null, Length: >= 40 and <= 4000000 } info)
            throw new InvalidDataException("Choose original PNG files up to 4 MB each.");
        var bytes = new byte[info.Length];
        await using var input = File.OpenRead(path);
        await input.ReadExactlyAsync(bytes.AsMemory(), token).ConfigureAwait(false);
        if (input.Length != bytes.Length) throw new InvalidDataException("A frame changed during import.");
        using var data = new MemoryStream(bytes, false);
        using var codec = SKCodec.Create(data);
        if (codec is null || codec.EncodedFormat != SKEncodedImageFormat.Png ||
            codec.Info.Width is < 128 or > 1280 || codec.Info.Height is < 128 or > 720 ||
            codec.Info.Width % 2 != 0 || codec.Info.Height % 2 != 0)
            throw new InvalidDataException("Use PNG frames with even dimensions between 128 × 128 and 1280 × 720.");
        using var bitmap = SKBitmap.Decode(bytes) ?? throw new InvalidDataException("A PNG frame could not be read.");
        return (bytes, bitmap.Width, bitmap.Height);
    }

    private async Task ImportFramesAsync(CancellationToken token)
    {
        var rate = Choice("importRate", ImportRates);
        var paths = await PickFramesAsync("New sequence · Select PNG files in one folder", true);
        if (paths.Length == 0) return;
        await DemandAsync(token);
        var frames = new byte[paths.Length][];
        long size = 0;
        var width = 0;
        var height = 0;
        for (var i = 0; i < paths.Length; i++)
        {
            Status($"Reading frame {i + 1} of {paths.Length}…");
            var path = paths[i];
            var image = await Task.Run(() => ReadImageAsync(path, token), token);
            if (i == 0) { width = image.Width; height = image.Height; }
            if (image.Width != width || image.Height != height)
                throw new InvalidDataException($"Frame {i + 1} does not match the first frame’s dimensions.");
            if ((size += image.Png.Length) > 201326592)
                throw new InvalidDataException("Choose up to 192 MiB of source images.");
            frames[i] = image.Png;
        }
        var metadata = new MotionGeneratedSource(Guid.NewGuid(), "sequence", Path.GetFileName(paths[0]),
            Path.GetFileName(paths[^1]), "PNG sequence", 0, "png", "1", []);
        await DemandAsync(token);
        Status("Saving original frames…");
        var session = await Task.Run(() => _projects.PublishAsync(metadata, width, height, rate, frames, token), token);
        await DemandAsync(CancellationToken.None);
        Bind(session, frames);
        Status($"Saved {frames.Length} frames at {rate} fps. Original files are unchanged.");
    }

    private async Task RepairAsync(MotionMissingFrameException missing, CancellationToken token)
    {
        var chosen = await PickFramesAsync($"Relink frame {missing.Index + 1} · Choose the original PNG", false);
        if (chosen.Length == 0) return;
        await DemandAsync(token);
        var frame = await Task.Run(() => ReadImageAsync(chosen.Single(), token), token);
        await DemandAsync(token);
        await _projects.RestoreMissingAsync(missing, frame.Png, token);
        await OpenAsync(missing.ProjectId, token);
        Status($"Recovered frame {missing.Index + 1} from the matching source.");
    }
}
#endif
