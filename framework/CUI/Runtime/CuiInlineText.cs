using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;

namespace CakeOS.Cui.Runtime;

/// <summary>A passive label anchored at a UTF-16 boundary in the original text.
/// Several labels at one boundary retain their supplied order. Actions and
/// attachment identities remain with the owning control.</summary>
public sealed record CuiInlinePill(int Offset, string Label, string Icon);

/// <summary>Immutable text presentation shared by a text input and a message
/// body. Only a typed span is a pill. Pasting an object character grants nothing.</summary>
public sealed class CuiInlineText
{
    public const char ObjectCharacter = '\uFFFC';
    public string Plain { get; }
    public string Display { get; }
    public IReadOnlyList<CuiInlinePill> Pills { get; }
    internal Func<string, IBrush, IImage?> Icon { get; }
    internal bool Editable { get; }

    public CuiInlineText(string plain, IReadOnlyList<CuiInlinePill> pills,
        Func<string, IBrush, IImage?> icon, bool editable = false)
    {
        Plain = plain ?? throw new ArgumentNullException(nameof(plain));
        Icon = icon ?? throw new ArgumentNullException(nameof(icon));
        Editable = editable;
        Pills = Array.AsReadOnly(pills.ToArray());
        if (Pills.Count == 0) { Display = plain; return; }
        var content = new StringBuilder(plain.Length + Pills.Count);
        var offset = 0;
        foreach (var pill in Pills)
        {
            if (string.IsNullOrWhiteSpace(pill.Label) || string.IsNullOrWhiteSpace(pill.Icon) ||
                pill.Offset < offset || pill.Offset > plain.Length ||
                pill.Offset > 0 && pill.Offset < plain.Length && char.IsHighSurrogate(plain[pill.Offset - 1]) &&
                    char.IsLowSurrogate(plain[pill.Offset]))
                throw new ArgumentException("Inline labels and icons require ordered text boundaries.", nameof(pills));
            content.Append(plain, offset, pill.Offset - offset).Append(ObjectCharacter);
            offset = pill.Offset;
        }
        Display = content.Append(plain, offset, plain.Length - offset).ToString();
    }

    public override string ToString() => Plain;

    public int DisplayIndex(int pill) => Pills[pill].Offset + pill;

    public int PlainPosition(int position)
    {
        position = Math.Clamp(position, 0, Display.Length);
        var count = 0;
        while (count < Pills.Count && DisplayIndex(count) < position) count++;
        return position - count;
    }

    public int DisplayPosition(int position, bool afterPills = true)
    {
        position = Math.Clamp(position, 0, Plain.Length);
        var count = 0;
        while (count < Pills.Count && (Pills[count].Offset < position ||
            afterPills && Pills[count].Offset == position)) count++;
        return position + count;
    }
}

/// <summary>One layout run for one editor position. Native line breaking,
/// hit-testing, selection and caret geometry all use the same measured width.</summary>
internal sealed class CuiPillRun : DrawableTextRun
{
    private readonly FormattedText _label;
    private readonly IImage? _icon;
    private readonly IImage? _remove;
    private readonly IBrush _background;
    private readonly IPen? _edge;
    private readonly double _scale;
    public override TextRunProperties Properties { get; }
    public override Size Size { get; }
    public override double Baseline { get; }

    internal static double CloseWidth(double size) => 22 * size / 14;

    internal CuiPillRun(Control target, CuiInlineText document, CuiInlinePill pill, TextRunProperties style,
        double available, bool selected)
    {
        Properties = style;
        var em = style.FontRenderingEmSize;
        _scale = em / 14;
        IBrush Brush(string name, IBrush fallback) =>
            target.TryFindResource(name, out var value) && value is IBrush brush ? brush : fallback;
        var ink = Brush("CuiTextBrush", style.ForegroundBrush ?? Brushes.Black);
        _background = Brush("CuiAccentSoftBrush", Brush("CuiInputSurfaceBrush", Brushes.Transparent));
        _edge = selected ? new Pen(Brush("CuiFocusBrush", ink), 2 * _scale) : null;
        _icon = document.Icon(pill.Icon, ink);
        _remove = document.Editable ? document.Icon("close", ink) : null;
        var horizontal = (document.Editable ? 49 : 36) * _scale;
        var limit = Math.Max(1, Math.Min(178 * _scale, available - horizontal - 1));
        var label = pill.Label.ReplaceLineEndings(" ");
        _label = new FormattedText(label, CultureInfo.CurrentCulture, target.FlowDirection,
            new Typeface(style.Typeface.FontFamily, FontStyle.Normal, FontWeight.SemiBold, style.Typeface.Stretch),
            em * 0.88, ink)
        {
            MaxTextWidth = limit,
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis
        };
        var height = Math.Max(26 * _scale, _label.Height + 8 * _scale);
        Size = new Size(Math.Min(limit, _label.WidthIncludingTrailingWhitespace) + horizontal, height);
        Baseline = (height - _label.Height) / 2 + _label.Baseline;
    }

    public override void Draw(DrawingContext drawingContext, Point origin)
    {
        var radius = Size.Height / 2 - 2 * _scale;
        var middle = origin.Y + Size.Height / 2;
        var box = new Rect(origin.X + 2 * _scale, middle - radius, Size.Width - 4 * _scale, 2 * radius);
        drawingContext.DrawRectangle(_background, _edge, box, radius, radius);
        if (_icon is not null)
            DrawIcon(drawingContext, _icon, origin.X + 8 * _scale, middle - 7 * _scale, 14 * _scale);
        drawingContext.DrawText(_label, new Point(origin.X + 26 * _scale, middle - _label.Height / 2));
        if (_remove is not null)
            DrawIcon(drawingContext, _remove, origin.X + Size.Width - 20 * _scale, middle - 7 * _scale, 14 * _scale);
    }

    private static void DrawIcon(DrawingContext context, IImage image, double x, double y, double size)
    {
        // DrawingImage applies its viewbox scale to the destination origin.
        // Keep that origin local and position the vector within this text run.
        using (context.PushTransform(Matrix.CreateTranslation(x, y)))
            context.DrawImage(image, new Rect(0, 0, size, size));
    }
}

internal sealed class CuiPillSource : ITextSource
{
    private readonly string _text;
    private readonly TextRunProperties _style;
    private readonly IReadOnlyList<ValueSpan<TextRunProperties>>? _overrides;
    private readonly Dictionary<int, CuiPillRun> _tokens = [];
    private readonly int[] _indices;

    internal CuiPillSource(CuiFormattedTextPresenter owner, CuiInlineText document, string combined,
        int caret, int compositionLength, TextRunProperties style,
        IReadOnlyList<ValueSpan<TextRunProperties>>? overrides, double width)
    {
        _text = combined;
        _style = style;
        _overrides = overrides;
        _indices = new int[document.Pills.Count];
        var first = Math.Min(owner.SelectionStart, owner.SelectionEnd);
        var end = Math.Max(owner.SelectionStart, owner.SelectionEnd);
        for (var i = 0; i < _indices.Length; i++)
        {
            var at = document.DisplayIndex(i);
            var key = _indices[i] = at < caret ? at : at + compositionLength;
            var selected = compositionLength == 0 && owner.ShowSelectionHighlight && at >= first && at < end;
            _tokens.Add(key, new CuiPillRun(owner, document, document.Pills[i], style, width, selected));
        }
    }

    public TextRun? GetTextRun(int textSourceIndex)
    {
        if ((uint)textSourceIndex >= _text.Length) return null;
        if (_tokens.TryGetValue(textSourceIndex, out var pill)) return pill;
        var next = ~Array.BinarySearch(_indices, textSourceIndex);
        var end = next < _indices.Length ? _indices[next] : _text.Length;
        var style = _style;
        if (_overrides is not null)
        {
            foreach (var overlay in _overrides)
            {
                if (overlay.Start > textSourceIndex) { end = Math.Min(end, overlay.Start); break; }
                if (textSourceIndex >= overlay.Start + overlay.Length) continue;
                style = overlay.Value;
                end = Math.Min(end, overlay.Start + overlay.Length);
                break;
            }
        }
        return new TextCharacters(_text.AsMemory(textSourceIndex, end - textSourceIndex), style);
    }
}

/// <summary>The read-only version is an inline child of a selectable text
/// block. It uses exactly the same type, theme and measurement as the editor.</summary>
internal sealed class CuiMessagePill : Control
{
    private readonly CuiInlineText _document;
    private readonly CuiInlinePill _pill;
    private CuiPillRun? _run;

    internal CuiMessagePill(CuiInlineText document, CuiInlinePill pill)
    {
        _document = document;
        _pill = pill;
        AutomationProperties.SetName(this, pill.Label);
        ToolTip.SetTip(this, pill.Label);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var style = new GenericTextRunProperties(new Typeface(TextElement.GetFontFamily(this)),
            TextElement.GetFontSize(this), foregroundBrush: TextElement.GetForeground(this));
        _run = new CuiPillRun(this, _document, _pill, style, availableSize.Width, false);
        SetValue(TextBlock.BaselineOffsetProperty, _run.Baseline);
        return _run.Size;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextElement.FontSizeProperty || change.Property == TextElement.FontFamilyProperty ||
            change.Property == TextElement.ForegroundProperty) InvalidateMeasure();
    }

    public override void Render(DrawingContext context) => _run?.Draw(context, default);
}
