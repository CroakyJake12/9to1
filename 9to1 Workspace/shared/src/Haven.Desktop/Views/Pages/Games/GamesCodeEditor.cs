using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;

namespace Haven.Desktop.Views.Pages.Games;

internal enum GamesCodeLanguage { Plain, GdScript, CSharp, GodotScene }
internal enum GamesCodeTokenKind { Plain, Keyword, Type, Number, String, Comment, Annotation, Section }
internal readonly record struct GamesCodeToken(int Start, int Length, GamesCodeTokenKind Kind);
internal readonly record struct GamesCodeGutterLine(int Number, double Top, double Height);

/// <summary>
/// Native TextBox editing with a presentation-only, bounded lexical colour layer.
/// CUI's existing formatted presenter owns shaping, selection, caret hit testing and
/// IME; this component never assigns Text, handles editing keys or owns undo state.
/// Exceeding a presentation budget removes decoration, never source characters.
/// </summary>
internal sealed class GamesCodeEditor : TextBox
{
    private const int MaximumGutterCharacters = 2 * 1024 * 1024;
    private const int MaximumGutterLines = 131072;
    private readonly LineGutter _gutter;
    private TextPresenter? _presenter;
    private ScrollViewer? _scroll;
    private TextLayout? _lineLayout;
    private (int Number, double Top, double Height)[] _lineMetrics = [];
    private string? _lexedText;
    private GamesCodeLanguage _lexedLanguage;
    private GamesCodeToken[]? _tokens;
    private int _lineCount = 1;
    private bool _initialised;
    private bool _themeRefreshQueued;
    private bool _sourceGutterLimited;

    protected override Type StyleKeyOverride => typeof(TextBox);
    public GamesCodeLanguage Language { get; private set; }
    public bool HighlightingLimited { get; private set; }
    public bool LineNumbersLimited { get; private set; }

    public GamesCodeEditor()
    {
        _gutter = new(this);
        CuiPropertyPresentation.Attach(this);
        Default("AcceptsReturn", true);
        Default("AcceptsTab", true);
        Default("TextWrapping", TextWrapping.NoWrap);
        Default("VerticalContentAlignment", VerticalAlignment.Top);
        Default("InnerLeftContent", _gutter);
        ScrollViewer.SetHorizontalScrollBarVisibility(this, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(this, ScrollBarVisibility.Auto);
        ResourcesChanged += (_, _) => QueueThemeRefresh();
        ActualThemeVariantChanged += (_, _) => QueueThemeRefresh();
        _initialised = true;
        RefreshTypography();
        RefreshSource();
    }

    // Negative authored order supplies component defaults while allowing the
    // owning CUI Input's explicit properties and resource bindings to win.
    private void Default(string property, object value) => CuiPropertyPresentation.Set(this, property, value,
        CuiPropertyLevel.Instance, "Games native code input", -1000);

    public void SetLanguage(string? relativePath)
    {
        var language = System.IO.Path.GetExtension(relativePath ?? string.Empty).ToLowerInvariant() switch
        {
            ".gd" => GamesCodeLanguage.GdScript,
            ".cs" => GamesCodeLanguage.CSharp,
            ".tscn" or ".tres" or ".godot" => GamesCodeLanguage.GodotScene,
            _ => GamesCodeLanguage.Plain
        };
        if (Language == language) return;
        Language = language;
        RefreshPresentation();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (!_initialised) return;
        if (change.Property == TextProperty) RefreshSource();
        else if (change.Property == ForegroundProperty || change.Property == BackgroundProperty) RefreshPresentation();
        if (change.Property == FontFamilyProperty || change.Property == FontSizeProperty ||
            change.Property == FontWeightProperty || change.Property == LineHeightProperty)
            _gutter.InvalidateMeasure();
        _gutter.InvalidateVisual();
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        if (_scroll is not null) _scroll.PropertyChanged -= ScrollChanged;
        if (_presenter is not null)
        {
            _presenter.PropertyChanged -= PresenterChanged;
            _presenter.LayoutUpdated -= PresenterLayoutUpdated;
        }
        base.OnApplyTemplate(e);
        _presenter = e.NameScope.Find<TextPresenter>("PART_TextPresenter");
        _scroll = e.NameScope.Find<ScrollViewer>("PART_ScrollViewer");
        if (_scroll is not null) _scroll.PropertyChanged += ScrollChanged;
        if (_presenter is not null)
        {
            _presenter.PropertyChanged += PresenterChanged;
            _presenter.LayoutUpdated += PresenterLayoutUpdated;
        }
        _lineLayout = null;
        _gutter.InvalidateVisual();
    }

    private void ScrollChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ScrollViewer.OffsetProperty || e.Property == ScrollViewer.ViewportProperty ||
            e.Property == BoundsProperty) _gutter.InvalidateVisual();
    }
    private void PresenterChanged(object? sender, AvaloniaPropertyChangedEventArgs e) => _gutter.InvalidateVisual();
    private void PresenterLayoutUpdated(object? sender, EventArgs e) => _gutter.InvalidateVisual();

    private void QueueThemeRefresh()
    {
        if (!_initialised || _themeRefreshQueued) return;
        _themeRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _themeRefreshQueued = false;
            RefreshTypography();
            RefreshPresentation();
            _gutter.InvalidateMeasure();
            _gutter.InvalidateVisual();
        }, DispatcherPriority.Background);
    }

    private void RefreshTypography()
    {
        Default("FontFamily", this.TryFindResource("CuiFontFamilyCode", out var family) && family is FontFamily font
            ? font : new FontFamily("monospace"));
        Default("FontSize", this.TryFindResource("CuiFontSizeCode", out var size) && size is double value && double.IsFinite(value)
            ? Math.Max(12, value) : 13d);
    }

    private void RefreshSource()
    {
        var source = Text ?? string.Empty;
        _lineCount = 1;
        _sourceGutterLimited = source.Length > MaximumGutterCharacters;
        if (!_sourceGutterLimited)
            for (var i = 0; i < source.Length; i++)
                if (source[i] == '\n' || source[i] == '\r' && (i + 1 == source.Length || source[i + 1] != '\n'))
                    if (++_lineCount > MaximumGutterLines) { _sourceGutterLimited = true; break; }
        LineNumbersLimited = _sourceGutterLimited;
        _lineLayout = null;
        RefreshPresentation();
        _gutter.InvalidateMeasure();
        _gutter.InvalidateVisual();
    }

    private void RefreshPresentation()
    {
        var source = Text ?? string.Empty;
        HighlightingLimited = false;
        if (Language == GamesCodeLanguage.Plain)
        {
            CuiFormattedTextInput.SetPresentation(this, null);
            return;
        }
        if (!string.Equals(_lexedText, source, StringComparison.Ordinal) || _lexedLanguage != Language)
        {
            _lexedText = source;
            _lexedLanguage = Language;
            _tokens = GamesCodeSyntax.Lex(source, Language);
        }
        if (_tokens is null)
        {
            HighlightingLimited = true;
            CuiFormattedTextInput.SetPresentation(this, null);
            return;
        }
        var ink = ResourceColour("CuiTextBrush") ?? (Foreground as ISolidColorBrush)?.Color;
        var background = (Background as ISolidColorBrush)?.Color ?? ResourceColour("CuiInputSurfaceBrush") ?? ResourceColour("CuiPanelBrush");
        var highContrast = this.TryFindResource("CuiHighContrast", out var contrast) && contrast is true;
        Color? Colour(string key)
        {
            var colour = highContrast ? ink : ResourceColour(key) ?? ink;
            return colour is { } c && background is { } b ? CuiContrast.EnsureForegroundContrast(c, b, highContrast ? 7 : 4.5) : colour;
        }
        var comment = Colour("CuiTextSoftBrush");
        var keyword = Colour("CuiInformationBrush");
        var literal = Colour("CuiSuccessBrush");
        var number = Colour("CuiAttentionBrush");
        var runs = new CuiFormattedTextRun[_tokens.Length];
        for (var i = 0; i < _tokens.Length; i++)
        {
            var token = _tokens[i];
            var colour = token.Kind switch
            {
                GamesCodeTokenKind.Comment => comment,
                GamesCodeTokenKind.String => literal,
                GamesCodeTokenKind.Number => number,
                GamesCodeTokenKind.Keyword or GamesCodeTokenKind.Type or GamesCodeTokenKind.Annotation or GamesCodeTokenKind.Section => keyword,
                _ => null
            };
            runs[i] = new(source.Substring(token.Start, token.Length),
                FontWeight: token.Kind is GamesCodeTokenKind.Keyword or GamesCodeTokenKind.Section ? FontWeight.Bold : null,
                FontStyle: token.Kind == GamesCodeTokenKind.Comment ? FontStyle.Italic : null,
                Foreground: colour);
        }
        CuiFormattedTextInput.SetPresentation(this, new(source, runs));
    }

    private Color? ResourceColour(string key) => this.TryFindResource(key, out var value) ? value switch
    {
        ISolidColorBrush brush => brush.Color,
        Color colour => colour,
        _ => null
    } : null;

    private IBrush ResourceBrush(string key) => this.TryFindResource(key, out var value) && value is IBrush brush
        ? brush : Foreground ?? Brushes.Black;

    /// <summary>Actual shaped lines in gutter coordinates, including native scrolling.
    /// Wrapped continuations have no duplicate logical number. This is also the test
    /// observation seam; it is the same collection consumed by the gutter renderer.</summary>
    internal IReadOnlyList<GamesCodeGutterLine> VisibleLineNumbers()
    {
        if (_presenter is null || _scroll is null || _sourceGutterLimited) return [];
        var layout = _presenter.TextLayout;
        if (!ReferenceEquals(_lineLayout, layout))
        {
            _lineLayout = layout;
            LineNumbersLimited = layout.TextLines.Count > MaximumGutterLines;
            _lineMetrics = [];
            if (LineNumbersLimited) return [];
            var metrics = new List<(int, double, double)>(Math.Min(layout.TextLines.Count, _lineCount));
            var top = 0d; var number = 1; var firstVisualLine = true;
            foreach (var line in layout.TextLines)
            {
                if (firstVisualLine) metrics.Add((number, top, line.Height));
                top += line.Height;
                firstVisualLine = line.NewLineLength > 0;
                if (firstVisualLine) number++;
            }
            _lineMetrics = metrics.ToArray();
        }
        var origin = _presenter.TranslatePoint(default, _gutter);
        if (origin is null || _lineMetrics.Length == 0) return [];
        var height = Math.Min(_gutter.Bounds.Height, _scroll.Viewport.Height);
        var low = 0; var high = _lineMetrics.Length;
        while (low < high)
        {
            var mid = low + (high - low) / 2;
            var row = _lineMetrics[mid];
            if (row.Top + row.Height + origin.Value.Y <= 0) low = mid + 1; else high = mid;
        }
        var result = new List<GamesCodeGutterLine>();
        for (var i = low; i < _lineMetrics.Length && result.Count < 2048; i++)
        {
            var row = _lineMetrics[i]; var y = row.Top + origin.Value.Y;
            if (y >= height) break;
            result.Add(new(row.Number, y, row.Height));
        }
        return result;
    }

    private sealed class LineGutter : Control
    {
        private readonly GamesCodeEditor _owner;
        public LineGutter(GamesCodeEditor owner)
        {
            _owner = owner;
            IsHitTestVisible = false;
            Focusable = false;
            ClipToBounds = true;
        }
        private FormattedText Number(string text) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(_owner.FontFamily), _owner.FontSize, _owner.ResourceBrush("CuiTextSoftBrush"));
        protected override Size MeasureOverride(Size availableSize)
        {
            var digits = Math.Max(2, _owner._lineCount.ToString(CultureInfo.InvariantCulture).Length);
            return new(Math.Ceiling(Number(new string('8', digits)).Width) + 20, 0);
        }
        public override void Render(DrawingContext context)
        {
            base.Render(context);
            var height = Math.Min(Bounds.Height, _owner._scroll?.Viewport.Height ?? Bounds.Height);
            using var clip = context.PushClip(new Rect(0, 0, Bounds.Width, Math.Max(0, height)));
            var visible = _owner.VisibleLineNumbers();
            context.DrawLine(new Pen(_owner.ResourceBrush("CuiLineBrush"), 1), new(Bounds.Width - 7, 0), new(Bounds.Width - 7, height));
            if (_owner.LineNumbersLimited)
            {
                context.DrawText(Number("…"), new(2, 0));
                return;
            }
            foreach (var row in visible)
            {
                var text = Number(row.Number.ToString(CultureInfo.InvariantCulture));
                context.DrawText(text, new(Bounds.Width - 13 - text.Width, row.Top + (row.Height - text.Height) / 2));
            }
        }
    }
}

/// <summary>Highlighting only, not a language validator. The scan is linear and
/// bounded by characters and coalesced runs. Interpolated C# strings are coloured
/// as one literal; expressions within them are intentionally not parsed.</summary>
internal static class GamesCodeSyntax
{
    internal const int MaximumCharacters = 256 * 1024;
    internal const int MaximumTokens = 8192;
    private static readonly HashSet<string> GdKeywords = new(StringComparer.Ordinal)
    {
        "and", "as", "assert", "await", "break", "breakpoint", "class", "class_name", "const", "continue",
        "elif", "else", "enum", "extends", "false", "for", "func", "if", "in", "is", "match", "not", "null",
        "or", "pass", "preload", "return", "self", "signal", "static", "super", "true", "var", "void", "while", "when"
    };
    private static readonly HashSet<string> CsKeywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "async", "await", "base", "break", "case", "catch", "checked", "class", "const", "continue",
        "default", "delegate", "do", "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed", "for",
        "foreach", "if", "implicit", "in", "interface", "internal", "is", "lock", "namespace", "new", "null", "operator",
        "out", "override", "params", "partial", "private", "protected", "public", "readonly", "record", "ref", "required",
        "return", "sealed", "sizeof", "stackalloc", "static", "struct", "switch", "this", "throw", "true", "try", "typeof",
        "unchecked", "unsafe", "using", "var", "virtual", "volatile", "when", "where", "while", "with", "yield"
    };
    private static readonly HashSet<string> Types = new(StringComparer.Ordinal)
    {
        "bool", "byte", "char", "decimal", "double", "float", "int", "long", "object", "sbyte", "short", "string", "uint",
        "ulong", "ushort", "void", "AABB", "Array", "Basis", "Callable", "Color", "Dictionary", "NodePath", "Object",
        "PackedByteArray", "PackedColorArray", "PackedFloat32Array", "PackedFloat64Array", "PackedInt32Array", "PackedInt64Array",
        "PackedStringArray", "PackedVector2Array", "PackedVector3Array", "PackedVector4Array", "Plane", "Projection", "Quaternion",
        "Rect2", "Rect2i", "RID", "Signal", "String", "StringName", "Transform2D", "Transform3D", "Vector2", "Vector2i",
        "Vector3", "Vector3i", "Vector4", "Vector4i", "ExtResource", "SubResource"
    };

    internal static GamesCodeToken[]? Lex(string text, GamesCodeLanguage language)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > MaximumCharacters) return null;
        if (text.Length == 0) return [];
        if (language == GamesCodeLanguage.Plain) return [new(0, text.Length, GamesCodeTokenKind.Plain)];
        var tokens = new List<GamesCodeToken>();
        var lineStart = true;
        for (var i = 0; i < text.Length;)
        {
            var start = i;
            var kind = GamesCodeTokenKind.Plain;
            var c = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (language == GamesCodeLanguage.GdScript && c == '#' ||
                language == GamesCodeLanguage.GodotScene && c == ';' ||
                language == GamesCodeLanguage.CSharp && c == '/' && next == '/')
            {
                while (i < text.Length && text[i] is not ('\r' or '\n')) i++;
                kind = GamesCodeTokenKind.Comment;
            }
            else if (language == GamesCodeLanguage.CSharp && c == '/' && next == '*')
            {
                i += 2;
                while (i < text.Length && !(text[i] == '*' && i + 1 < text.Length && text[i + 1] == '/')) i++;
                i = Math.Min(text.Length, i + 2);
                kind = GamesCodeTokenKind.Comment;
            }
            else if (TryString(text, i, language, out var end))
            {
                i = end;
                kind = GamesCodeTokenKind.String;
            }
            else if (language == GamesCodeLanguage.CSharp && c == '@' && IdentifierStart(next))
                i = IdentifierEnd(text, i + 1); // Escaped identifiers are not keywords.
            else if (language == GamesCodeLanguage.GdScript && c == '@' && IdentifierStart(next))
            {
                i = IdentifierEnd(text, i + 1);
                kind = GamesCodeTokenKind.Annotation;
            }
            else if (language == GamesCodeLanguage.GodotScene && lineStart && c == '[')
            {
                i++;
                while (i < text.Length && text[i] is ' ' or '\t') i++;
                i = IdentifierEnd(text, i);
                kind = GamesCodeTokenKind.Section;
            }
            else if (char.IsAsciiDigit(c) || c == '.' && char.IsAsciiDigit(next))
            {
                i = NumberEnd(text, i);
                kind = GamesCodeTokenKind.Number;
            }
            else if (IdentifierStart(c))
            {
                i = IdentifierEnd(text, i);
                var word = text.Substring(start, i - start);
                if ((language == GamesCodeLanguage.CSharp ? CsKeywords : GdKeywords).Contains(word)) kind = GamesCodeTokenKind.Keyword;
                else if (Types.Contains(word)) kind = GamesCodeTokenKind.Type;
            }
            else i = Math.Max(end, i + (char.IsHighSurrogate(c) && char.IsLowSurrogate(next) ? 2 : 1));
            if (kind == GamesCodeTokenKind.Plain && c is '\r' or '\n') lineStart = true;
            else if (kind != GamesCodeTokenKind.Plain || !char.IsWhiteSpace(c)) lineStart = false;
            if (tokens.Count > 0 && tokens[^1].Kind == kind)
            {
                var prior = tokens[^1];
                tokens[^1] = prior with { Length = prior.Length + i - start };
            }
            else
            {
                if (tokens.Count == MaximumTokens) return null;
                tokens.Add(new(start, i - start, kind));
            }
        }
        return tokens.ToArray();
    }

    private static bool IdentifierStart(char c) => c == '_' || char.IsLetter(c);
    private static int IdentifierEnd(string text, int i)
    {
        while (i < text.Length && (text[i] == '_' || char.IsLetterOrDigit(text[i]))) i++;
        return i;
    }

    private static int NumberEnd(string text, int i)
    {
        if (i + 1 < text.Length && text[i] == '0' && text[i + 1] is 'x' or 'X' or 'b' or 'B')
        {
            var hex = text[i + 1] is 'x' or 'X'; i += 2;
            while (i < text.Length && (text[i] == '_' || (hex ? char.IsAsciiHexDigit(text[i]) : text[i] is '0' or '1'))) i++;
            return i;
        }
        while (i < text.Length && (char.IsAsciiDigit(text[i]) || text[i] == '_')) i++;
        if (i < text.Length && text[i] == '.' && (i + 1 == text.Length || text[i + 1] != '.'))
        {
            i++;
            while (i < text.Length && (char.IsAsciiDigit(text[i]) || text[i] == '_')) i++;
        }
        if (i < text.Length && text[i] is 'e' or 'E')
        {
            var exponent = i + 1;
            if (exponent < text.Length && text[exponent] is '+' or '-') exponent++;
            if (exponent < text.Length && char.IsAsciiDigit(text[exponent]))
            {
                i = exponent + 1;
                while (i < text.Length && (char.IsAsciiDigit(text[i]) || text[i] == '_')) i++;
            }
        }
        return i;
    }

    private static bool TryString(string text, int start, GamesCodeLanguage language, out int end)
    {
        var i = start;
        var verbatim = false;
        if (language == GamesCodeLanguage.CSharp)
        {
            // Treat interpolated/raw forms as one literal, without evaluating braces.
            if (text[i] == '@') { verbatim = true; i++; }
            while (i < text.Length && text[i] == '$') i++;
            if (i < text.Length && text[i] == '@' && !verbatim) { verbatim = true; i++; }
        }
        else if (language == GamesCodeLanguage.GdScript && text[i] == 'r' && i + 1 < text.Length && text[i + 1] is '\'' or '"') i++;
        // Publish the examined prefix even on failure. A run of '$' without a
        // quote must be consumed once, not rescanned from each following '$'.
        if (i >= text.Length || text[i] is not ('\'' or '"')) { end = i; return false; }
        var quote = text[i++];
        var delimiter = 1;
        if (!verbatim && language != GamesCodeLanguage.GodotScene && (language != GamesCodeLanguage.CSharp || quote == '"'))
        {
            var cursor = i;
            while (cursor < text.Length && text[cursor] == quote &&
                (language == GamesCodeLanguage.CSharp || cursor - i < 2)) cursor++;
            if (cursor - i >= 2)
            {
                delimiter = language == GamesCodeLanguage.CSharp ? cursor - i + 1 : 3;
                i += delimiter - 1;
            }
        }
        while (i < text.Length)
        {
            if (!verbatim && !(language == GamesCodeLanguage.CSharp && delimiter > 1) && text[i] == '\\')
            { i = Math.Min(text.Length, i + 2); continue; }
            if (delimiter == 1 && !verbatim && text[i] is '\r' or '\n') break;
            if (text[i] != quote) { i++; continue; }
            if (verbatim && i + 1 < text.Length && text[i + 1] == quote) { i += 2; continue; }
            var cursor = i + 1;
            while (cursor - i < delimiter && cursor < text.Length && text[cursor] == quote) cursor++;
            if (cursor - i == delimiter) { i = cursor; break; }
            i = cursor;
        }
        end = i;
        return true;
    }
}
