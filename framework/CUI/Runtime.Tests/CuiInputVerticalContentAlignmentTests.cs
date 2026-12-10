using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui;
using Xunit;

namespace CakeOS.Cui.Runtime.Tests;

/// <summary>Asserts rendered presenter and placeholder positions for automatic
/// and authored short/long fields, including inline override precedence.</summary>
public sealed class CuiInputVerticalContentAlignmentTests
{
    [Fact]
    public async Task Short_and_long_align_actual_text_and_respect_inline_overrides()
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch(() =>
        {
            using var loader = new CuiControlLoader();
            var loaded = loader.LoadMarkup("""
                <Container Type="Vertical Stack">
                  <Input Type="Short" ID="short" Height="40" Padding="12 4" FontSize="13" PlaceholderText="Search"/>
                  <Input Type="Text" ID="automatic" Height="40" Padding="12 4" FontSize="13" Value="Two"/>
                  <Input Type="Long" ID="long" Height="60" Padding="12 4" FontSize="13" Value="alpha&#10;beta"/>
                  <Input Type="Text" ID="automatic-multiline" Height="60" Padding="12 4" FontSize="13" AcceptsReturn="True" Value="alpha&#10;beta"/>
                  <Input Type="Short" ID="override" Height="40" Padding="12 4" FontSize="13" VerticalContentAlignment="Top" Value="Five"/>
                </Container>
                """);
            Assert.Empty(loaded.Diagnostics);
            var root = Assert.IsType<CuiContainerControl>(loaded.Root);
            loader.WireBindings(root);
            var fields = root.AuthoredChildren.Select(control => Assert.IsType<TextBox>(control)).ToArray();
            var window = new Window { Content = root, Width = 420, Height = 325 };
            try
            {
                window.Show(); Pump(window);
                Assert.False(fields[0].AcceptsReturn);
                Assert.True(fields[2].AcceptsReturn);
                Assert.InRange(TopY(fields[2]), 0, 6);
                Assert.InRange(TopY(fields[3]), 0, 6);
                Assert.InRange(TopY(fields[4]), 0, 6);
                Centered(fields[1], Presenter(fields[1]));
                var placeholder = fields[0].GetVisualDescendants().OfType<TextBlock>()
                    .Single(control => control.Text == "Search");
                Centered(fields[0], placeholder);
                fields[0].Text = "Typed";
                Pump(window);
                Centered(fields[0], Presenter(fields[0]));
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task Dropdown_defaults_center_left_and_respects_effective_alignment()
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch(() =>
        {
            using var loader = new CuiControlLoader();
            var loaded = loader.LoadMarkup("""
                <Container Type="Vertical Stack">
                   <Input Type="Select" ID="default" Height="48" Padding="12 4" PlaceholderText="Choose"/>
                   <Input Type="Select" ID="override" Height="48" Padding="12 4" VerticalContentAlignment="Top" HorizontalContentAlignment="Right"/>
                </Container>
                """);
            Assert.Empty(loaded.Diagnostics);
            var root = Assert.IsType<CuiContainerControl>(loaded.Root);
            loader.WireBindings(root);
            var normal = Assert.IsType<ComboBox>(root.AuthoredChildren[0]);
            var overridden = Assert.IsType<ComboBox>(root.AuthoredChildren[1]);
            normal.ItemsSource = new[] { "One" };
            overridden.ItemsSource = new[] { "Two" };
            overridden.SelectedIndex = 0;
            var window = new Window { Content = root, Width = 360, Height = 180 };
            try
            {
                window.Show(); Pump(window);
                var placeholder = normal.GetVisualDescendants().OfType<TextBlock>()
                    .Single(control => control.Name == "PART_CuiSelectionPlaceholder");
                Assert.Equal(Avalonia.Layout.HorizontalAlignment.Left, placeholder.HorizontalAlignment);
                Centered(normal, placeholder);
                normal.SelectedIndex = 0; Pump(window);
                Assert.Equal(Avalonia.Layout.HorizontalAlignment.Left, Selected(normal).HorizontalContentAlignment);
                Assert.Equal(Avalonia.Layout.VerticalAlignment.Center, Selected(normal).VerticalContentAlignment);
                Assert.Equal(Avalonia.Layout.HorizontalAlignment.Right, Selected(overridden).HorizontalContentAlignment);
                Assert.Equal(Avalonia.Layout.VerticalAlignment.Top, Selected(overridden).VerticalContentAlignment);
            }
            finally { window.Close(); }
        }, CancellationToken.None);

        static ContentPresenter Selected(ComboBox input) => input.GetVisualDescendants()
            .OfType<ContentPresenter>().Single(control => control.Name == "PART_CuiSelectionDisplay");
    }

    private static void Centered(Control field, Control text)
    {
        var center = text.TranslatePoint(new Point(0, text.Bounds.Height / 2), field)!.Value.Y;
        Assert.InRange(center, field.Bounds.Height / 2 - 2.5, field.Bounds.Height / 2 + 2.5);
    }

    private static double TopY(TextBox input) => Presenter(input).TranslatePoint(default, input)!.Value.Y;
    private static TextPresenter Presenter(TextBox input) => input.GetVisualDescendants().OfType<TextPresenter>().Single();

    private static void Pump(Window window) { window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
}
