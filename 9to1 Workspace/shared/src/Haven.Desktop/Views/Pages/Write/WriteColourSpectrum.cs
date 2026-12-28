using Avalonia.Media;
using Haven.UI;

namespace Haven.Desktop.Views.Pages.Write;

/// <summary>Document ink, independent of the workspace accent. The swatches
/// and the continuous controls share one value with the editable hex field.</summary>
internal sealed class WriteColourSpectrum : HavenElement, IHavenDrawCommandSource, IHavenPointerInputTarget, IHavenKeyboardInputTarget
{
    private const int Columns = 10;
    private const double PaletteTop = 4, Cell = 25, PlaneTop = 116, PlaneHeight = 104, HueTop = 235;
    private static readonly HavenSolidBrush White = new(255, 255, 255, 255);
    private static readonly HavenSolidBrush Black = new(255, 0, 0, 0);
    private static readonly HavenLinearGradientBrush Shade = new([new(0, 0, 0, 0), Black], true);
    private static readonly HavenLinearGradientBrush Spectrum = new(Enumerable.Range(0, 7)
        .Select(i => Ink(HsvColor.FromHsv(i * 60 % 360, 1, 1).ToRgb())).ToArray());
    private static readonly Color[] Swatches = BuildSwatches();
    private HsvColor _colour;
    private bool _showAdvanced;

    public bool ShowAdvanced
    {
        get => _showAdvanced;
        set
        {
            if (_showAdvanced == value) return;
            _showAdvanced = value;
            SetValue(HavenProperties.Height, HavenLength.Px(value ? 264 : 108));
            Accessibility.AccessibleName = value ? "Colour palette, saturation, brightness and hue" : "Colour palette";
            Accessibility.Description = value ? "Choose a swatch or drag in the spectrum. You can also enter the hexadecimal colour." : "Choose a colour swatch. Expand advanced colour for a spectrum and hexadecimal input.";
            Invalidate();
        }
    }
    private enum Drag { None, Plane, Hue, Swatch }
    private Drag _drag;

    public WriteColourSpectrum(Color initial)
    {
        _colour = initial.ToHsv();
        Accessibility.Role = HavenAccessibleRole.Slider;
        Accessibility.Focusable = true;
        Accessibility.AccessibleName = "Colour palette";
        Accessibility.Description = "Choose a colour swatch. Expand advanced colour for a spectrum and hexadecimal input.";
        SetValue(HavenProperties.Width, HavenLength.Percent(100));
        SetValue(HavenProperties.Height, HavenLength.Px(108));
        SetValue(HavenProperties.Cursor, HavenCursor.Crosshair);
    }

    public event Action<Color>? Changed;
    public event Action<Color>? Picked;
    private static HavenSolidBrush Ink(Color colour) => new(colour.A, colour.R, colour.G, colour.B);
    public void SetColour(Color colour) { _colour = colour.ToHsv(); Invalidate(); }

    private static Color[] BuildSwatches()
    {
        var values = new List<Color>();
        foreach (var (s, v) in new[] { (.25, 1d), (.55, .98), (.8, .84), (.87, .52) })
        {
            values.Add(HsvColor.FromHsv(0, 0, values.Count switch { 0 => 1, 10 => .72, 20 => .38, _ => 0 }).ToRgb());
            foreach (int h in new[] { 356, 25, 49, 97, 152, 184, 213, 256, 317 })
                values.Add(HsvColor.FromHsv(h, s, v).ToRgb());
        }
        return values.ToArray();
    }

    private HavenRect Swatch(int index)
    {
        var step = Bounds.Width / Columns;
        return new(Bounds.X + index % Columns * step + 2, Bounds.Y + PaletteTop + index / Columns * Cell + 2,
            Math.Max(1, step - 4), Cell - 4);
    }

    public void Draw(HavenDrawingContext context, double opacity)
    {
        if (Bounds.Width < 1) return;
        var current = _colour.ToRgb();
        for (int i = 0; i < Swatches.Length; i++)
        {
            var rect = Swatch(i);
            context.Add(new HavenFillRoundedRectCommand(rect, Ink(Swatches[i]), 5, opacity));
            if (current == Swatches[i])
                context.Add(new HavenIconCommand(rect, "check", _colour.V > .8 ? Black : White, opacity));
        }

        if (!_showAdvanced) return;
        var plane = new HavenRect(Bounds.X, Bounds.Y + PlaneTop, Bounds.Width, PlaneHeight);
        var hue = Ink(HsvColor.FromHsv(_colour.H, 1, 1).ToRgb());
        context.Add(new HavenFillRoundedRectCommand(plane, new HavenLinearGradientBrush([White, hue]), 9, opacity));
        context.Add(new HavenFillRoundedRectCommand(plane, Shade, 9, opacity));
        var ramp = new HavenRect(Bounds.X, Bounds.Y + HueTop, Bounds.Width, 16);
        context.Add(new HavenFillRoundedRectCommand(ramp, Spectrum, 8, opacity));
        Marker(plane.X + plane.Width * _colour.S, plane.Y + plane.Height * (1 - _colour.V), Ink(current));
        Marker(ramp.X + ramp.Width * _colour.H / 360, ramp.Y + 8, hue);
        void Marker(double x, double y, HavenSolidBrush ink)
        {
            context.Add(new HavenEllipseCommand(new(x - 8, y - 8, 16, 16), White, new HavenPen(Black, 1), opacity));
            context.Add(new HavenEllipseCommand(new(x - 5, y - 5, 10, 10), ink, null, opacity));
        }
    }

    public bool PointerPressed(HavenPointerInput input)
    {
        if (input.Button != HavenPointerButton.Primary || Bounds.Width <= 0) return false;
        var y = input.LocalPosition.Y;
        _drag = !_showAdvanced || y < PlaneTop - 6 ? Drag.Swatch : y < HueTop - 7 ? Drag.Plane : Drag.Hue;
        return Update(input);
    }

    public bool PointerMoved(HavenPointerInput input) => Update(input);
    public bool PointerReleased(HavenPointerInput input)
    {
        var swatch = _drag == Drag.Swatch;
        var accepted = Update(input);
        _drag = Drag.None;
        if (accepted && swatch && Bounds.Contains(input.Position)) Picked?.Invoke(_colour.ToRgb());
        return accepted;
    }

    public bool PointerCancelled(HavenPointerInput input) { _drag = Drag.None; return true; }

    private bool Update(HavenPointerInput input)
    {
        var (x, y) = input.LocalPosition;
        var fraction = Math.Clamp(x / Math.Max(1, Bounds.Width), 0, 1);
        if (_drag == Drag.Swatch)
        {
            var column = Math.Clamp((int)(fraction * Columns), 0, Columns - 1);
            var row = (int)Math.Floor((y - PaletteTop) / Cell);
            if (row is < 0 or > 3) return false;
            _colour = Swatches[row * Columns + column].ToHsv();
        }
        else if (_drag == Drag.Plane)
            _colour = HsvColor.FromHsv(_colour.H, fraction, Math.Clamp(1 - (y - PlaneTop) / PlaneHeight, 0, 1));
        else if (_drag == Drag.Hue)
            _colour = HsvColor.FromHsv(fraction * 359.99, _colour.S, _colour.V);
        else return false;
        Invalidate();
        Changed?.Invoke(_colour.ToRgb());
        return true;
    }

    public bool KeyDown(HavenKeyInput input)
    {
        if (!_showAdvanced)
        {
            if (input.Key is HavenKey.Enter or HavenKey.Space)
            {
                Picked?.Invoke(_colour.ToRgb());
                return true;
            }
            int offset = input.Key switch
            {
                HavenKey.Left => -1, HavenKey.Right => 1,
                HavenKey.Up => -Columns, HavenKey.Down => Columns, _ => 0
            };
            if (offset == 0) return false;
            var current = Array.FindIndex(Swatches, colour => colour == _colour.ToRgb());
            var index = Math.Clamp((current < 0 ? 0 : current) + offset, 0, Swatches.Length - 1);
            _colour = Swatches[index].ToHsv();
            Invalidate();
            Changed?.Invoke(_colour.ToRgb());
            return true;
        }
        if (input.Key is not (HavenKey.Left or HavenKey.Right)) return false;
        var delta = input.Key == HavenKey.Left ? -1 : 1;
        _colour = input.Shift ? HsvColor.FromHsv(_colour.H, Math.Clamp(_colour.S + delta * .04, 0, 1), _colour.V)
            : input.Control ? HsvColor.FromHsv(_colour.H, _colour.S, Math.Clamp(_colour.V + delta * .04, 0, 1))
            : HsvColor.FromHsv((_colour.H + delta * 4 + 360) % 360, _colour.S, _colour.V);
        Invalidate();
        Changed?.Invoke(_colour.ToRgb());
        return true;
    }
}
