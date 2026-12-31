using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using CakeOS.Cui.Runtime;

namespace Haven.Desktop.Views.Pages.Terminal;

/// <summary>Specialised cell renderer in the authored CUI container. All surrounding
/// controls, layout and actions belong to Terminal.cui.</summary>
internal sealed class TerminalViewport : CuiContainerControl
{
    private readonly Action<TerminalViewport> _activate;
    private readonly Typeface _face;
    private readonly double _width, _height;
    private readonly Dictionary<uint, IBrush> _palette = [];
    private TerminalScreen? _screen;

    public TerminalViewport(string family, Action<TerminalViewport> activate) : base("Overlay")
    {
        Focusable = true;
        ClipToBounds = true;
        _activate = activate;
        _face = new Typeface(family);
        var sample = Format("M", _face, Brushes.White);
        _width = Math.Max(1, sample.WidthIncludingTrailingWhitespace);
        _height = Math.Ceiling(sample.Height + 2);
        SizeChanged += (_, _) => ResizeScreen();
        GotFocus += (_, _) => { _activate(this); InvalidateVisual(); };
        LostFocus += (_, _) => InvalidateVisual();
        PointerPressed += (_, _) => Focus();
        PointerWheelChanged += (_, e) =>
        {
            if (_screen is null) return;
            _screen.Scroll((int)Math.Round(e.Delta.Y * 3));
            e.Handled = true;
        };
        KeyDown += (_, e) =>
        {
            if (!e.Handled && IsFocused && _screen is { } screen)
                e.Handled = screen.KeyDown(e.Key, e.KeyModifiers);
        };
        TextInput += (_, e) =>
        {
            if (!IsFocused || e.Handled || string.IsNullOrEmpty(e.Text) || _screen is not { Live: true } screen) return;
            if (!e.Text.Any(char.IsControl)) screen.Send(Encoding.UTF8.GetBytes(e.Text));
            e.Handled = true;
        };
    }

    public TerminalScreen? Screen
    {
        get => _screen;
        set
        {
            if (ReferenceEquals(_screen, value)) return;
            _screen = value;
            ResizeScreen();
            InvalidateVisual();
        }
    }

    private void ResizeScreen()
    {
        if (_screen is null || Bounds.Width < 1 || Bounds.Height < 1) return;
        _ = _screen.ResizeAsync(Math.Clamp((int)((Bounds.Width - 16) / _width), 2, 512),
            Math.Clamp((int)((Bounds.Height - 16) / _height), 2, 256));
    }

    private static FormattedText Format(string text, Typeface face, IBrush ink) =>
        new(text, CultureInfo.CurrentCulture, Avalonia.Media.FlowDirection.LeftToRight, face, 14, ink);

    private IBrush Colour(uint argb, IBrush fallback)
    {
        if (argb == 0) return fallback;
        if (_palette.TryGetValue(argb, out var colour)) return colour;
        if (_palette.Count >= 512) _palette.Clear();
        return _palette[argb] = new SolidColorBrush(Color.FromUInt32(argb));
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_screen is not { } screen) return;
        screen.Snapshot();
        var ink = this.TryFindResource("CuiTextBrush", out var text) && text is IBrush fg ? fg : Brushes.White;
        var paper = this.TryFindResource("CuiPanelBrush", out var panel) && panel is IBrush bg ? bg : Brushes.Black;
        if (IsFocused) context.DrawRectangle(null, new Pen(ink), new Rect(Bounds.Size).Deflate(1));
        var history = screen.HistoryLines;
        for (var i = 0; i < history.Length; i++)
            context.DrawText(Format(history[i], _face, ink), new Point(8, 8 + i * _height));
        var data = screen.Frame;
        var glyph = new StringBuilder(8);
        for (var i = 0; i < (screen.Rows - history.Length) * screen.Columns; i++)
        {
            var k = i * 9;
            var flags = data[k + 8];
            var reversed = (flags & 1) != 0;
            var front = Colour(data[k + 6], ink);
            var back = Colour(data[k + 7], paper);
            if (reversed) (front, back) = (back, front);
            var x = 8 + i % screen.Columns * _width;
            var y = 8 + (i / screen.Columns + history.Length) * _height;
            if (reversed || data[k + 7] != 0) context.FillRectangle(back, new Rect(x, y, _width, _height));
            if (screen.Offset == 0 && i == screen.Cursor && screen.Live)
                context.FillRectangle(front, new Rect(x, y + _height - 2, _width, 2));
            if (data[k] is 0 or uint.MaxValue) continue;
            glyph.Clear();
            for (var j = 0; j < 6 && data[k+j] != 0; j++)
                if (Rune.TryCreate((int)data[k+j], out var rune)) glyph.Append(rune.ToString());
            var face = (flags & 10) == 0 ? _face : new Typeface(_face.FontFamily,
                (flags & 8) != 0 ? FontStyle.Italic : FontStyle.Normal,
                (flags & 2) != 0 ? FontWeight.Bold : FontWeight.Normal);
            context.DrawText(Format(glyph.ToString(), face, front), new Point(x, y));
            if ((flags & 4) != 0) context.FillRectangle(front, new Rect(x, y + _height - 2, _width, 1));
            if ((flags & 16) != 0) context.FillRectangle(front, new Rect(x, y + _height / 2, _width, 1));
        }
    }
}
