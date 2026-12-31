using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CakeOS.Cui.Runtime;
using HavenOS.Apps.MiniComputer;

namespace Haven.Desktop.Views.Pages.MiniComputer;

internal sealed class GuestDisplay : CuiContainerControl
{
    private readonly Dictionary<Key, uint> _keys = [];
    private readonly Action _lost;
    private WriteableBitmap? _image;
    private GuestFramebuffer? _viewer;
    private CancellationToken _token;
    private byte _buttons;
    private int _x, _y;
    private int _pending;

    public GuestDisplay(Action lost) : base("Overlay")
    {
        _lost = lost;
        ClipToBounds = true;
        KeyDown += (_, e) => KeyChange(e, true);
        KeyUp += (_, e) => KeyChange(e, false);
        LostFocus += (_, _) => ReleaseInput();
        PointerPressed += (_, e) =>
        {
            if (!Controlling || !Destination.Contains(e.GetPosition(this))) return;
            Focus();
            e.Pointer.Capture(this);
            Move(e);
        };
        PointerMoved += (_, e) => { if (IsFocused) Move(e); };
        PointerReleased += (_, e) =>
        {
            if (!Controlling) return;
            Move(e);
            if (_buttons == 0) e.Pointer.Capture(null);
        };
        PointerCaptureLost += (_, _) => ReleaseInput();
        PointerWheelChanged += (_, e) =>
        {
            if (!Controlling || !IsFocused) return;
            Move(e);
            PointerEvent((byte)(_buttons | (e.Delta.Y > 0 ? 8 : 16)));
            PointerEvent(_buttons);
        };
    }

    public void Attach(GuestFramebuffer viewer, CancellationToken token)
    {
        _viewer = viewer;
        _token = token;
        Focusable = viewer.CanControl;
    }

    public void Detach()
    {
        _viewer = null;
        _keys.Clear();
        _buttons = 0;
        Focusable = false;
        _image?.Dispose();
        _image = null;
        InvalidateVisual();
    }

    public void Publish(GuestFramebuffer viewer, int width, int height, byte[] pixels)
    {
        if (!ReferenceEquals(_viewer, viewer) || _token.IsCancellationRequested) return;
        if (_image is null || _image.PixelSize.Width != width || _image.PixelSize.Height != height)
        {
            _image?.Dispose();
            _image = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96),
                PixelFormat.Bgra8888, AlphaFormat.Opaque);
        }
        using (var output = _image.Lock())
        {
            for (var y = 0; y < height; y++)
                Marshal.Copy(pixels, y * width * 4, output.Address + y * output.RowBytes, width * 4);
        }
        InvalidateVisual();
    }

    private Rect Destination
    {
        get
        {
            if (_image is null) return default;
            var size = _image.Size;
            var scale = Math.Min(Bounds.Width / size.Width, Bounds.Height / size.Height);
            var width = size.Width * scale;
            var height = size.Height * scale;
            return new Rect((Bounds.Width - width) / 2, (Bounds.Height - height) / 2, width, height);
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_image is not null && !_token.IsCancellationRequested) context.DrawImage(_image, Destination);
    }

    private bool Controlling => _viewer is { CanControl: true } && !_token.IsCancellationRequested && _image is not null;

    private void Move(PointerEventArgs e)
    {
        if (!Controlling || _image is null) return;
        var bounds = Destination;
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        var point = e.GetCurrentPoint(this);
        var p = point.Properties;
        _x = Math.Clamp((int)((point.Position.X - bounds.X) * _image.PixelSize.Width / bounds.Width), 0, _image.PixelSize.Width - 1);
        _y = Math.Clamp((int)((point.Position.Y - bounds.Y) * _image.PixelSize.Height / bounds.Height), 0, _image.PixelSize.Height - 1);
        _buttons = (byte)((p.IsLeftButtonPressed ? 1 : 0) | (p.IsMiddleButtonPressed ? 2 : 0) | (p.IsRightButtonPressed ? 4 : 0));
        PointerEvent(_buttons);
        e.Handled = true;
    }

    private void PointerEvent(byte buttons)
    {
        var x = _x;
        var y = _y;
        _ = InputAsync((viewer, token) => viewer.PointerAsync(x, y, buttons, token));
    }

    private void KeyChange(KeyEventArgs e, bool down)
    {
        if (!Controlling || !IsFocused || e.Handled) return;
        if (down && e.Key == Key.Escape && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            ReleaseInput();
            _lost();
            e.Handled = true;
            return;
        }
        uint key;
        if (down)
        {
            key = e.Key switch
            {
                Key.Enter => 0xff0d, Key.Back => 0xff08, Key.Tab => 0xff09, Key.Escape => 0xff1b,
                Key.Home => 0xff50, Key.Left => 0xff51, Key.Up => 0xff52, Key.Right => 0xff53,
                Key.Down => 0xff54, Key.PageUp => 0xff55, Key.PageDown => 0xff56, Key.End => 0xff57,
                Key.Insert => 0xff63, Key.Delete => 0xffff, Key.LeftShift => 0xffe1, Key.RightShift => 0xffe2,
                Key.LeftCtrl => 0xffe3, Key.RightCtrl => 0xffe4, Key.LeftAlt => 0xffe9, Key.RightAlt => 0xffea,
                _ when (int)e.Key >= (int)Key.F1 && (int)e.Key <= (int)Key.F12 => (uint)(0xffbe + (int)e.Key - (int)Key.F1),
                _ => Symbol(e.KeySymbol)
            };
            if (key == 0) return;
            _keys[e.Key] = key;
        }
        else if (!_keys.Remove(e.Key, out key)) return;
        e.Handled = true;
        _ = InputAsync((viewer, token) => viewer.KeyAsync(key, down, token));
    }

    private static uint Symbol(string? value)
    {
        if (string.IsNullOrEmpty(value) || !Rune.TryGetRuneAt(value, 0, out var rune) || Rune.IsControl(rune)) return 0;
        return (uint)(rune.Value <= 255 ? rune.Value : 0x01000000 | rune.Value);
    }

    private void ReleaseInput()
    {
        if (!Controlling) return;
        foreach (var symbol in _keys.Values.ToArray())
            _ = InputAsync((viewer, token) => viewer.KeyAsync(symbol, false, token));
        _keys.Clear();
        if (_buttons != 0) PointerEvent(0);
        _buttons = 0;
    }

    private async Task InputAsync(Func<GuestFramebuffer, CancellationToken, Task> action)
    {
        if (!Controlling || _viewer is not { } viewer) return;
        if (_pending >= 64) { _lost(); return; }
        _pending++;
        try { await action(viewer, _token); }
        catch (Exception) { if (_viewer == viewer) _lost(); }
        finally { _pending--; }
    }

    public override void Dispose()
    {
        Detach();
        base.Dispose();
    }
}
