using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;

namespace CakeOS.Apps.Boards.App;

/// <summary>The board owns the source bytes. The mounted 9UI block owns its decoded preview.</summary>
internal sealed class BoardPicture(BoardsViewModel owner, RichBoardBlock block)
    : ICuiBindingContext, ICuiActionDispatcher, INotifyPropertyChanged
{
    private readonly RichImageView _picture = block.Image ?? new();
    private readonly IBrush _outline = owner.SelectedBlockId == block.Id ? BoardsTheme.AccentBrush : Brushes.Transparent;
    private CancellationTokenSource? _lifetime;
    private Bitmap? _bitmap;
    private IImage? _pixels;
    private string? _error;
    private bool _loading;

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Mount(StackPanel shell)
    {
        var theme = BoardsTheme.SurfaceThemeContext;
        Control? previous = null;
        shell.AttachedToVisualTree += (_, _) =>
        {
            if (previous is not null) shell.Children.Remove(previous);
            var loader = BoardsCuiDocuments.CreateLoader(theme);
            try
            {
                previous = Build(loader);
                shell.Children.Add(previous);
            }
            catch
            {
                loader.Dispose();
                throw;
            }
        };
    }

    private Control Build(CuiControlLoader loader)
    {
        loader.SetBindingContext(this);
        loader.SetActionDispatcher(this);
        var (root, diagnostics) = loader.TryLoad(BoardsCuiDocuments.Load(BoardsCuiDocuments.PictureSourceName));
        if (root is null)
        {
            throw new InvalidOperationException("Board picture loader: " +
                string.Join(", ", diagnostics.Select(diagnostic => diagnostic.Code)));
        }
        loader.WireBindings(root);
        // Loading must not depend on realising the initially hidden image frame.
        root.PointerPressed += (_, _) =>
        {
            if (_pixels is not null) owner.FocusBlock(block.Id);
        };
        root.Loaded += (_, _) =>
        {
            if (_lifetime is not null) return;
            _lifetime = new CancellationTokenSource();
            _ = LoadAsync(_lifetime.Token);
        };
        root.DetachedFromVisualTree += (_, _) =>
        {
            _lifetime?.Cancel();
            _lifetime?.Dispose();
            _lifetime = null;
            _loading = false;
            _pixels = null;
            _error = null;
            Changed();
            _bitmap?.Dispose();
            _bitmap = null;
            loader.Dispose();
        };
        return root;
    }

    private async Task LoadAsync(CancellationToken token)
    {
        if (_loading || token.IsCancellationRequested || _pixels is not null) return;
        _loading = true;
        _error = null;
        Changed();
        try
        {
            var bytes = await owner.ResolveImageBytesAsync(block.Id, token);
            token.ThrowIfCancellationRequested();
            if (bytes is null)
            {
                _error = "Image unavailable. Check that the original file is with the board.";
                return;
            }
            await Task.Run(() => CuiRasterAsset.Inspect(bytes), token);
            token.ThrowIfCancellationRequested();
            using var stream = new MemoryStream(bytes, writable: false);
            var bitmap = new Bitmap(stream);
            _bitmap = bitmap;
            var size = bitmap.PixelSize;
            var left = Math.Clamp((int)Math.Round(size.Width * _picture.CropLeft), 0, size.Width - 1);
            var top = Math.Clamp((int)Math.Round(size.Height * _picture.CropTop), 0, size.Height - 1);
            var right = Math.Clamp((int)Math.Round(size.Width * (1 - _picture.CropRight)), left + 1, size.Width);
            var bottom = Math.Clamp((int)Math.Round(size.Height * (1 - _picture.CropBottom)), top + 1, size.Height);
            _pixels = left == 0 && top == 0 && right == size.Width && bottom == size.Height
                ? bitmap : new CroppedBitmap(bitmap, new PixelRect(left, top, right - left, bottom - top));
            var measured = DisplaySize;
            _picture.DisplaySize = (measured.Width, measured.Height);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            ArgumentException or InvalidOperationException or NotSupportedException)
        {
            if (!token.IsCancellationRequested)
            {
                _bitmap?.Dispose();
                _bitmap = null;
                _error = "Couldn’t display this picture. Check the file and try again.";
            }
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                _loading = false;
                Changed();
            }
        }
    }

    private Size DisplaySize
    {
        get
        {
            if (_pixels is null) return new Size(1, 1);
            var size = _pixels.Size;
            var width = _picture.FitMode == "natural" || _picture.Width <= 0 ? size.Width : _picture.Width;
            var height = _picture.FitMode == "cover"
                ? _picture.Height > 0 ? _picture.Height : _picture.Width > 0 ? width * .67 : size.Height
                : _picture.KeepAspectRatio || _picture.Height <= 0 ? width * size.Height / size.Width : _picture.Height;
            var scale = Math.Min(1, 720 / Math.Max(width, height));
            return new Size(width * scale, height * scale);
        }
    }

    private void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));

    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        if (_lifetime is null || cancellationToken.IsCancellationRequested || _error is null ||
            !ReferenceEquals(owner.FindBlock(block.Id)?.Image, _picture)) return ValueTask.CompletedTask;
        return command switch
        {
            "RetryPicture" => new ValueTask(LoadAsync(_lifetime.Token)),
            "ReplacePicture" when owner.CanChoosePicture && owner.CanEdit && owner.IsEditMode =>
                new ValueTask(owner.ReplaceImageAsync(block.Id)),
            _ => ValueTask.CompletedTask
        };
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Alternative" => string.IsNullOrWhiteSpace(_picture.AltText) ? _picture.DisplayName : _picture.AltText,
            "Alignment" => _picture.Alignment switch { "center" => "Center", "right" => "Right", _ => "Left" },
            "Fit" => _picture.FitMode switch { "cover" => "UniformToFill", "fill" => "Fill", _ => "Uniform" },
            "Pixels" => _pixels,
            "DisplayWidth" => DisplaySize.Width,
            "DisplayHeight" => DisplaySize.Height,
            "Rotation" => _picture.RotationDegrees,
            "Ready" => _pixels is not null,
            "Outline" => _outline,
            "Loading" => _pixels is null && _error is null,
            "Message" => _error ?? "",
            "Failed" => _error is not null,
            "CanReplace" => owner.CanChoosePicture && owner.CanEdit && owner.IsEditMode,
            "Caption" => _picture.Caption ?? "",
            "HasCaption" => !string.IsNullOrWhiteSpace(_picture.Caption),
            _ => null
        };
        return path == "Pixels" || value is not null;
    }
}
