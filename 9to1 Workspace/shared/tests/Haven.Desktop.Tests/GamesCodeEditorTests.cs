using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Desktop.Views.Pages.Games;

namespace Haven.Desktop.Tests;

public sealed class GamesCodeEditorTests
{
    private static GamesCodeTokenKind KindAt(GamesCodeToken[] tokens, int index) =>
        Assert.Single(tokens, token => index >= token.Start && index < token.Start + token.Length).Kind;

    private static GamesCodeToken[] Tokens(string source, GamesCodeLanguage language)
    {
        var tokens = GamesCodeSyntax.Lex(source, language);
        Assert.NotNull(tokens);
        var offset = 0;
        foreach (var token in tokens)
        {
            Assert.Equal(offset, token.Start);
            Assert.True(token.Length > 0);
            offset += token.Length;
            Assert.False(offset < source.Length && char.IsHighSurrogate(source[offset - 1]) && char.IsLowSurrogate(source[offset]));
        }
        Assert.Equal(source.Length, offset);
        Assert.Equal(source, string.Concat(tokens.Select(t => source.Substring(t.Start, t.Length))));
        return tokens;
    }

    [Fact]
    public void Csharp_literals_comments_directives_and_numbers_keep_exact_partition()
    {
        const string source = "#region Code\r\nvar title = \"😀 // literal \\\" quote\";\r\n// real comment\r\nfloat amount = 2.5e-3f + 0xFF;\n";
        var tokens = Tokens(source, GamesCodeLanguage.CSharp);
        Assert.Equal(GamesCodeTokenKind.Directive, KindAt(tokens, 0));
        Assert.Equal(GamesCodeTokenKind.Keyword, KindAt(tokens, source.IndexOf("var", StringComparison.Ordinal)));
        Assert.Equal(GamesCodeTokenKind.String, KindAt(tokens, source.IndexOf("// literal", StringComparison.Ordinal)));
        Assert.Equal(GamesCodeTokenKind.Comment, KindAt(tokens, source.IndexOf("// real", StringComparison.Ordinal)));
        Assert.Equal(GamesCodeTokenKind.Number, KindAt(tokens, source.IndexOf("2.5", StringComparison.Ordinal)));
        Assert.Equal(GamesCodeTokenKind.Number, KindAt(tokens, source.IndexOf("0xFF", StringComparison.Ordinal)));
    }

    [Fact]
    public void Incomplete_Csharp_and_unformatted_resources_preserve_every_character()
    {
        const string incomplete = "var text = \"\"\"😀\r\n// literal";
        var tokens = Tokens(incomplete, GamesCodeLanguage.CSharp);
        Assert.Equal(GamesCodeTokenKind.String, KindAt(tokens, incomplete.IndexOf("//", StringComparison.Ordinal)));
        var scene = Tokens("{\"name\":\"World\",\"dimension\":\"3d\"}\n", GamesCodeLanguage.Plain);
        Assert.Equal(GamesCodeTokenKind.Plain, Assert.Single(scene).Kind);
    }

    [Fact]
    public void Csharp_verbatim_raw_and_block_comments_remain_lexical_without_evaluating_interpolation()
    {
        const string source = "var path = @\"a\"\"//literal\"; /* block\ncomment */\nvar raw = \"\"\"C:\\ \"\"\"; // comment\nvar value = $\"{DoNotExecute()}\";";
        var tokens = Tokens(source, GamesCodeLanguage.CSharp);
        Assert.Equal(GamesCodeTokenKind.String, KindAt(tokens, source.IndexOf("//literal", StringComparison.Ordinal)));
        Assert.Equal(GamesCodeTokenKind.Comment, KindAt(tokens, source.IndexOf("block", StringComparison.Ordinal)));
        Assert.Equal(GamesCodeTokenKind.String, KindAt(tokens, source.IndexOf("C:\\", StringComparison.Ordinal)));
        Assert.Equal(GamesCodeTokenKind.Comment, KindAt(tokens, source.IndexOf("// comment", StringComparison.Ordinal)));
        Assert.Equal(GamesCodeTokenKind.String, KindAt(tokens, source.IndexOf("DoNotExecute", StringComparison.Ordinal)));
        Tokens("/* never closed", GamesCodeLanguage.CSharp);
    }

    [Fact]
    public void Character_and_run_budgets_decline_only_presentation()
    {
        Assert.Null(GamesCodeSyntax.Lex(new string('x', GamesCodeSyntax.MaximumCharacters + 1), GamesCodeLanguage.CSharp));
        Assert.Null(GamesCodeSyntax.Lex(string.Concat(Enumerable.Repeat("var a=1; ", 5000)), GamesCodeLanguage.CSharp));
        Assert.Empty(Tokens(string.Empty, GamesCodeLanguage.CSharp));
        Assert.Single(Tokens("literal plain bytes\r\n😀", GamesCodeLanguage.Plain));
    }

    [Fact]
    public void Long_ambiguous_prefixes_and_quote_runs_are_consumed_without_repeated_suffix_scans()
    {
        var dollars = new string('$', 60000) + "var @class = 1;";
        var tokens = Tokens(dollars, GamesCodeLanguage.CSharp);
        Assert.Equal(GamesCodeTokenKind.Plain, KindAt(tokens, dollars.IndexOf("class", StringComparison.Ordinal)));
        Assert.Single(Tokens(new string('"', 60000), GamesCodeLanguage.CSharp));
    }

    private sealed class Mounted : IDisposable
    {
        internal TextBox Editor { get; } = new();
        internal GamesCodeEditor Syntax { get; }
        internal Window Window { get; }
        internal CuiFormattedTextPresenter Presenter => Assert.Single(Editor.GetVisualDescendants().OfType<CuiFormattedTextPresenter>());
        internal ScrollViewer Scroll => Editor.GetVisualDescendants().OfType<ScrollViewer>().Single(x => x.Name == "PART_ScrollViewer");
        internal Mounted(string source, string path = "scripts/main.cs")
        {
            Syntax = new GamesCodeEditor(Editor);
            Syntax.SetLanguage(path);
            Editor.Text = source;
            Window = new() { Content = Editor, Width = 640, Height = 240 };
            Window.Show(); Editor.Focus(); Pump();
        }
        internal void Pump() { Dispatcher.UIThread.RunJobs(); Window.UpdateLayout(); }
        public void Dispose() => Window.Close();
    }

    private static string LayoutText(CuiFormattedTextPresenter presenter) => string.Concat(presenter.TextLayout.TextLines
        .SelectMany(line => line.TextRuns).OfType<ShapedTextRun>().Select(run => run.Text.ToString()));

    private static TextRunProperties ShapedAt(CuiFormattedTextPresenter presenter, int index)
    {
        var offset = 0;
        foreach (var run in presenter.TextLayout.TextLines.SelectMany(line => line.TextRuns).OfType<ShapedTextRun>())
        {
            if (index < offset + run.Length) return run.Properties;
            offset += run.Length;
        }
        throw new InvalidOperationException("Expected source character was absent from the native shaped layout.");
    }

    [AvaloniaFact]
    public async Task Native_editing_selection_copy_undo_and_redo_preserve_source_characters()
    {
        const string original = "var count = 1; // 😀";
        using var host = new Mounted(original);
        Assert.IsAssignableFrom<TextBox>(host.Editor);
        Assert.True(host.Editor.AcceptsTab);
        Assert.Equal(original, LayoutText(host.Presenter));
        Assert.Equal(FontWeight.Bold, ShapedAt(host.Presenter, 0).Typeface.Weight);
        host.Editor.CaretIndex = original.Length;
        host.Editor.SelectionStart = original.Length; host.Editor.SelectionEnd = original.Length;
        host.Window.KeyTextInput(" + 2"); host.Pump();
        Assert.Equal(original + " + 2", host.Editor.Text);
        Assert.Equal(host.Editor.Text, CuiFormattedTextInput.GetPresentation(host.Editor)!.Text);
        Assert.True(host.Editor.CanUndo);
        host.Editor.Undo(); host.Pump();
        Assert.Equal(original, host.Editor.Text);
        host.Editor.Redo(); host.Pump();
        Assert.Equal(original + " + 2", host.Editor.Text);
        host.Editor.Text = "var value = \"😀\"\r\n\t// exact trailing spaces  \r\n";
        host.Editor.SelectAll(); host.Pump();
        var exact = host.Editor.Text;
        Assert.Equal(exact, host.Editor.SelectedText);
        host.Editor.Copy(); host.Pump();
        Assert.Equal(exact, await host.Window.Clipboard!.TryGetTextAsync());
        Assert.Equal(exact, string.Concat(CuiFormattedTextInput.GetPresentation(host.Editor)!.Runs.Select(r => r.Text)));
    }

    [AvaloniaFact]
    public void Incremental_text_changes_replace_only_presentation_and_plain_language_remains_editable()
    {
        using var host = new Mounted("var label = \"# literal\"");
        Assert.Equal(GamesCodeLanguage.CSharp, host.Syntax.Language);
        var previous = CuiFormattedTextInput.GetPresentation(host.Editor);
        host.Editor.Text = "var label = 1 // comment";
        host.Pump();
        var changed = CuiFormattedTextInput.GetPresentation(host.Editor)!;
        Assert.NotSame(previous, changed);
        Assert.Equal(host.Editor.Text, changed.Text);
        Assert.Contains(changed.Runs, r => r.Text == "// comment" && r.FontStyle == FontStyle.Italic);
        host.Editor.SelectionStart = 4; host.Editor.SelectionEnd = 9;
        var caret = host.Editor.CaretIndex;
        host.Syntax.SetLanguage("readme.txt"); host.Pump();
        Assert.Null(CuiFormattedTextInput.GetPresentation(host.Editor));
        Assert.Equal("label", host.Editor.SelectedText);
        Assert.Equal(caret, host.Editor.CaretIndex);
        host.Syntax.SetLanguage("scripts/main.CS"); host.Pump();
        Assert.Equal(changed.Text, CuiFormattedTextInput.GetPresentation(host.Editor)!.Text);
        Assert.Equal("label", host.Editor.SelectedText);
    }

    [AvaloniaFact]
    public void Ime_preedit_stays_in_the_owned_native_presenter_and_never_mutates_source()
    {
        const string source = "var word = \"value\"";
        using var host = new Mounted(source);
        host.Editor.CaretIndex = 2; host.Editor.SelectionStart = 2; host.Editor.SelectionEnd = 2;
        host.Presenter.PreeditText = "中文"; host.Pump();
        Assert.Equal(source.Insert(2, "中文"), LayoutText(host.Presenter));
        Assert.Equal(source, host.Editor.Text);
        Assert.Equal(source, CuiFormattedTextInput.GetPresentation(host.Editor)!.Text);
        Assert.Contains(ShapedAt(host.Presenter, 2).TextDecorations!, d => d.Location == TextDecorationLocation.Underline);
        host.Presenter.PreeditText = null; host.Pump();
        Assert.Equal(source, LayoutText(host.Presenter));
        Assert.Equal(2, host.Editor.CaretIndex);
        Assert.Equal(2, host.Editor.SelectionStart); Assert.Equal(2, host.Editor.SelectionEnd);
    }

    [AvaloniaFact]
    public void Theme_changes_recolour_actual_runs_without_resetting_caret_selection_or_document()
    {
        const string source = "var label = \"value\" // comment";
        using var host = new Mounted(source);
        host.Editor.SelectionStart = 4; host.Editor.SelectionEnd = 9;
        var caret = host.Editor.CaretIndex;
        host.Editor.Resources["CuiTextBrush"] = Brushes.Black;
        host.Editor.Resources["CuiInputSurfaceBrush"] = Brushes.White;
        host.Editor.Resources["CuiInformationBrush"] = Brushes.DarkMagenta;
        host.Editor.Resources["CuiHighContrast"] = false;
        host.Pump();
        var normal = CuiFormattedTextInput.GetPresentation(host.Editor)!.Runs[0];
        Assert.NotNull(normal.Foreground);
        Assert.True(CuiContrast.Ratio(normal.Foreground.Value, Colors.White) >= 4.49);
        host.Editor.Resources["CuiHighContrast"] = true;
        host.Pump();
        var high = CuiFormattedTextInput.GetPresentation(host.Editor)!.Runs[0];
        Assert.NotEqual(normal.Foreground, high.Foreground);
        Assert.True(CuiContrast.Ratio(high.Foreground!.Value, Colors.White) >= 6.99);
        Assert.Equal(FontWeight.Bold, ShapedAt(host.Presenter, 0).Typeface.Weight);
        Assert.Equal(source, host.Editor.Text);
        Assert.Equal("label", host.Editor.SelectedText);
        Assert.Equal(caret, host.Editor.CaretIndex);
    }

    [AvaloniaFact]
    public void Gutter_uses_real_shaped_line_positions_after_scroll_and_font_change()
    {
        var source = string.Join("\r\n", Enumerable.Range(1, 80).Select(i => $"var value_{i} = {i} // actual source"));
        using var host = new Mounted(source);
        var gutter = Assert.IsAssignableFrom<Control>(host.Editor.InnerLeftContent);
        Assert.True(gutter.Bounds.Height > 0);
        Assert.Equal(1, host.Syntax.VisibleLineNumbers().First().Number);
        host.Scroll.Offset = new(0, 260); host.Pump();
        Assert.True(host.Syntax.VisibleLineNumbers().First().Number > 1);
        Assert.True(CuiPropertyPresentation.Set(host.Editor, "FontSize", 20d, CuiPropertyLevel.Instance, "code gutter test", 100));
        host.Pump();
        var rows = host.Syntax.VisibleLineNumbers();
        Assert.NotEmpty(rows);
        foreach (var row in rows)
        {
            var index = source.IndexOf($"var value_{row.Number} =", StringComparison.Ordinal);
            Assert.True(index >= 0);
            var actual = host.Presenter.TextLayout.HitTestTextPosition(index);
            var inGutter = host.Presenter.TranslatePoint(new(0, actual.Y), gutter)!.Value;
            Assert.InRange(Math.Abs(inGutter.Y - row.Top), 0, 0.01);
            Assert.InRange(Math.Abs(actual.Height - row.Height), 0, 0.01);
        }
        Assert.Equal(source, host.Editor.Text);
    }

    [AvaloniaFact]
    public void Large_source_keeps_all_text_and_tail_selection_when_highlighting_is_limited()
    {
        var source = new string('x', GamesCodeSyntax.MaximumCharacters + 1) + "\r\n# last 😀  ";
        var editor = new TextBox();
        var syntax = new GamesCodeEditor(editor);
        syntax.SetLanguage("large.cs"); editor.Text = source;
        Assert.True(syntax.HighlightingLimited);
        Assert.Null(CuiFormattedTextInput.GetPresentation(editor));
        Assert.Equal(source, editor.Text);
        editor.SelectionStart = source.Length - 11; editor.SelectionEnd = source.Length;
        Assert.Equal(source[^11..], editor.SelectedText);
        editor.Text = "var small = 1";
        Assert.False(syntax.HighlightingLimited);
        Assert.Equal(editor.Text, CuiFormattedTextInput.GetPresentation(editor)!.Text);
    }
}
