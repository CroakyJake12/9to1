using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.Input;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using HavenOS.Apps.Canvas;
using HavenOS.Home.NativeUI;

namespace CakeOS.Apps.Boards.App;

/// <summary>The board owns the source bytes. The mounted 9UI block owns its decoded preview.</summary>
internal sealed class BoardPicture(BoardsViewModel owner, RichBoardBlock block)
    : ICuiBindingContext, ICuiActionDispatcher, INotifyPropertyChanged
{
    private readonly RichImageView _picture = block.Image ?? new()
    {
        DisplayName = block.Text, Width = block.Width,
        Height = block.IsVector ? block.Height : 0,
        KeepAspectRatio = !block.IsVector, FitMode = block.IsVector ? "fill" : "contain"
    };
    private bool IsDrawing => block.Kind == "drawing";
    private static readonly object DrawingRoot = new();
    internal static bool IsDrawingRoot(Control control) => ReferenceEquals(control.Tag, DrawingRoot);
    private HomeProductivityCuiObjectSession? _drawing;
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
        if (IsDrawing)
        {
            // The 9UI lifecycle already captured the container's built-in
            // focus policy. Declare the drawing as a keyboard stop at instance
            // priority, below the runtime's interaction and permission gates.
            CuiPropertyPresentation.Set(root, "Focusable", true, CuiPropertyLevel.Instance, "Boards drawing selection");
            root.Tag = DrawingRoot;
            root.GotFocus += (_, _) => owner.FocusBlock(block.Id);
            root.KeyDown += (sender, args) =>
            {
                if (!args.Handled && !owner.IsDrawMode && owner.SelectedBlockId == block.Id &&
                    owner.CanCopyBlock(block.Id) && args.KeyModifiers is Avalonia.Input.KeyModifiers.Control or Avalonia.Input.KeyModifiers.Meta &&
                    args.Key is Avalonia.Input.Key.C or Avalonia.Input.Key.X or Avalonia.Input.Key.V)
                {
                    args.Handled = true;
                    _ = owner.TransferBlockAsync(block.Id, copy: args.Key != Avalonia.Input.Key.V, cut: args.Key == Avalonia.Input.Key.X);
                }
            };
        }
        root.AddHandler(InputElement.PointerPressedEvent, (_, args) =>
        {
            if ((_pixels is null && (!IsDrawing || _error is not null)) || owner.IsDrawMode ||
                !args.GetCurrentPoint(root).Properties.IsLeftButtonPressed) return;
            owner.FocusBlock(block.Id);
            if (IsDrawing)
            {
                if (FocusDrawing(root, NavigationMethod.Pointer)) args.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        root.Loaded += (_, _) =>
        {
            if (_lifetime is not null) return;
            owner.SelectionChanged += Changed;
            _lifetime = new CancellationTokenSource();
            _ = LoadAsync(_lifetime.Token);
            if (IsDrawing && block.Id == owner.SelectedBlockId)
                Dispatcher.UIThread.Post(() =>
                {
                    // A contextual action can rebuild this frame after closing
                    // its menu. Keep the keyboard on the selected drawing unless
                    // a field, popup or another page has acquired it since.
                    if (_lifetime is null || !root.IsEffectivelyVisible || !owner.IsEditMode || owner.IsDrawMode ||
                        owner.SelectedBlockId != block.Id || TopLevel.GetTopLevel(root) is not Window { IsActive: true } window)
                        return;
                    var focus = window.FocusManager?.GetFocusedElement() as Control;
                    if (focus is not null && !ReferenceEquals(focus, window) && focus.IsAttachedToVisualTree() &&
                        focus.IsEffectivelyVisible && focus.IsEffectivelyEnabled) return;
                    FocusDrawing(root, NavigationMethod.Unspecified);
                }, DispatcherPriority.Background);
        };
        root.DetachedFromVisualTree += (_, _) =>
        {
            owner.SelectionChanged -= Changed;
            _lifetime?.Cancel();
            _lifetime?.Dispose();
            _lifetime = null;
            _loading = false;
            _pixels = null;
            _error = null;
            Changed();
            _drawing?.Dispose();
            _drawing = null;
            _bitmap?.Dispose();
            _bitmap = null;
            loader.Dispose();
        };
        return root;
    }

    private static bool FocusDrawing(Control root, NavigationMethod method)
    {
        var accepted = root.Focus(method);
        if (Environment.GetEnvironmentVariable("BOARDS_DIAG") == "1")
        {
            var focus = TopLevel.GetTopLevel(root)?.FocusManager?.GetFocusedElement();
            Console.Error.WriteLine($"[Boards] Drawing focus {method}, accepted={accepted}, target={focus?.GetType().Name}, eligible={root.Focusable && root.IsEffectivelyEnabled && root.IsEffectivelyVisible}.");
        }
        return accepted;
    }

    private async Task LoadAsync(CancellationToken token)
    {
        if (_loading || token.IsCancellationRequested || _pixels is not null) return;
        _loading = true;
        _error = null;
        Changed();
        try
        {
            if (IsDrawing)
            {
                if (owner.Session is not ContractSessionAdapter adapter)
                    throw new InvalidOperationException("Open this drawing from its original board.");
                var page = owner.SelectedPageId;
                var drawing = await adapter.CaptureDrawingAsync(page, block.Id, token);
                token.ThrowIfCancellationRequested();
                if (owner.SelectedPageId != page || !ReferenceEquals(owner.Session, adapter) ||
                    owner.FindBlock(block.Id)?.Kind != "drawing") return;
                if (drawing.Shape is { } shape)
                {
                    _pixels = WorkBlockView.ShapeImage(shape);
                }
                else
                {
                    var scene = await Task.Run(() => CanvasSharedInkStrokeFactory.RenderGroup(drawing.Ink), token);
                    token.ThrowIfCancellationRequested();
                    if (owner.SelectedPageId != page || !ReferenceEquals(owner.Session, adapter) ||
                        owner.FindBlock(block.Id)?.Kind != "drawing") return;
                    _drawing = new HomeProductivityCuiObjectSession(scene.Rendered, drawing.Ink[0].LayerId);
                    _pixels = _drawing.BorrowRasterImage();
                }
                return;
            }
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
            ArgumentException or InvalidOperationException or NotSupportedException or System.Text.Json.JsonException or
            DllNotFoundException or EntryPointNotFoundException)
        {
            if (!token.IsCancellationRequested)
            {
                _bitmap?.Dispose();
                _bitmap = null;
                _drawing?.Dispose();
                _drawing = null;
                _pixels = null;
                _error = IsDrawing
                    ? "Couldn’t display this drawing. The original is still in the board."
                    : "Couldn’t display this picture. Check the file and try again.";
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
            // Reserve the final frame from document geometry before the
            // asynchronous raster is ready. Uniform fit preserves the exact
            // rendered stroke aspect inside that stable frame.
            if (_pixels is null && !IsDrawing) return new Size(1, 1);
            var size = block.InkSize is { Width: > 0, Height: > 0 } ink
                ? new Size(ink.Width, ink.Height)
                : _pixels?.Size ?? new Size(block.Width, block.Height);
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
            (IsDrawing ? owner.FindBlock(block.Id)?.Kind != "drawing" : !ReferenceEquals(owner.FindBlock(block.Id)?.Image, _picture)))
            return ValueTask.CompletedTask;
        return command switch
        {
            "RetryPicture" => new ValueTask(LoadAsync(_lifetime.Token)),
            "ReplacePicture" when !IsDrawing && owner.CanChoosePicture && owner.CanEdit && owner.IsEditMode =>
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
            "ReservedWidth" => IsDrawing && _pixels is null && _error is null ? DisplaySize.Width + 4 : 0d,
            "ReservedHeight" => _pixels is not null || _error is not null ? 0d :
                IsDrawing ? DisplaySize.Height + 4 : Math.Clamp(_picture.DisplaySize?.Height ?? _picture.Height, 0, 720),
            "DisplayWidth" => DisplaySize.Width,
            "DisplayHeight" => DisplaySize.Height,
            "Rotation" => _picture.RotationDegrees,
            "Ready" => _pixels is not null,
            "Outline" => owner.SelectedBlockId == block.Id ? BoardsTheme.AccentBrush : Brushes.Transparent,
            "Loading" => _pixels is null && _error is null,
            "Message" => _error ?? "",
            "Failed" => _error is not null,
            "Paper" => IsDrawing ? Brushes.White : Brushes.Transparent,
            "LoadingLabel" => IsDrawing ? "Loading drawing…" : "Loading image…",
            "CanReplace" => !IsDrawing && owner.CanChoosePicture && owner.CanEdit && owner.IsEditMode,
            "Caption" => _picture.Caption ?? "",
            "HasCaption" => !string.IsNullOrWhiteSpace(_picture.Caption),
            _ => null
        };
        return path == "Pixels" || value is not null;
    }
}
