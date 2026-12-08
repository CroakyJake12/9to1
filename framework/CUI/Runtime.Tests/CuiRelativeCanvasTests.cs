using Avalonia;
using Avalonia.Controls;
using CakeOS.Cui.Runtime;
using Xunit;

namespace CakeOS.Cui.Runtime.Tests;

public class CuiRelativeCanvasTests
{
    [Theory]
    [InlineData("49.3, 18.2", true)]
    [InlineData("50%, 50%", true)]
    [InlineData("101, 10", false)]
    [InlineData("NaN, 10", false)]
    [InlineData("20, InFinity", false)]
    [InlineData("1, 2, 3", false)]
    public void Position_requires_two_finite_percentages(string literal, bool valid) =>
        Assert.Equal(valid, CuiCanvasCoordinates.TryParse(literal, out _));

    [Fact]
    public void Canvas_centres_a_nested_stack_on_its_own_resizing_surface()
    {
        var result = CuiHeadlessRenderer.Render("""
            <Cui><Container Type="Canvas">
              <Container id="stack" Type="Vertical Stack" Position="49.3, 18.2" Width="60" Height="40">
                <Container id="first" Type="Vertical Stack" Height="10" /><Container id="second" Type="Vertical Stack" Height="10" />
              </Container>
            </Container></Cui>
            """);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        var root = Assert.IsType<CuiContainerControl>(result.Root);
        var canvas = Assert.IsType<CuiRelativeCanvasPanel>(root.Layout);
        var stack = Assert.IsType<CuiContainerControl>(Assert.Single(root.AuthoredChildren));
        Assert.IsType<StackPanel>(stack.Layout);
        Assert.Equal(2, stack.AuthoredChildren.Count);
        AssertCentre(new Size(320, 220));
        AssertCentre(new Size(520, 400));

        void AssertCentre(Size size)
        {
            root.Measure(size); root.Arrange(new Rect(size));
            var cell = Assert.Single(canvas.Children);
            Assert.Equal(size.Width * .493, cell.Bounds.Center.X, 3);
            Assert.Equal(size.Height * .182, cell.Bounds.Center.Y, 3);
        }
    }

    [Fact]
    public void Canvas_rechecks_overlap_on_resize_and_restores_the_hidden_item()
    {
        var result = CuiHeadlessRenderer.Render("""
            <Cui><Container Type="Canvas">
              <Container Type="Vertical Stack" Position="40, 50" Width="45" Height="24" OverlapEffect="Hide" />
              <Container Type="Vertical Stack" Position="60, 50" Width="45" Height="24" />
            </Container></Cui>
            """);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        var root = Assert.IsType<CuiContainerControl>(result.Root);
        root.Measure(new Size(100, 80)); root.Arrange(new Rect(new Size(100, 80)));
        Assert.True(root.Layout.Children[0].IsHitTestVisible);
        Assert.False(root.Layout.Children[1].IsHitTestVisible);
        root.Measure(new Size(400, 80)); root.Arrange(new Rect(new Size(400, 80)));
        Assert.True(root.Layout.Children[1].IsHitTestVisible);
        Assert.Equal(45, root.Layout.Children[1].Bounds.Width);
    }

    [Fact]
    public void Grid_preserves_its_tracks_and_applies_a_directional_overlap_event()
    {
        var result = CuiHeadlessRenderer.Render("""
            <Cui><Container Type="Grid" ColumnSizes="1fr 1fr">
              <Container Type="Vertical Stack" Column="0" />
              <Container Type="Vertical Stack" Column="0" OverlapEvent="Hide" />
              <Container Type="Vertical Stack" Column="1" />
            </Container></Cui>
            """);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        var root = Assert.IsType<CuiContainerControl>(result.Root);
        var grid = Assert.IsAssignableFrom<Grid>(root.Layout);
        root.Measure(new Size(240, 100)); root.Arrange(new Rect(new Size(240, 100)));
        Assert.Equal(2, grid.ColumnDefinitions.Count);
        Assert.True(grid.Children[0].IsHitTestVisible);
        Assert.False(grid.Children[1].IsHitTestVisible);
        Assert.True(grid.Children[2].IsHitTestVisible);
        Assert.Equal(120, grid.Children[2].Bounds.X);
    }
    [Theory]
    [InlineData("Share", 60, 60)]
    [InlineData("Squash", 20, 60)]
    [InlineData("Stretch", 70, 20)]
    public void Canvas_resolves_overlap_with_authored_policies(string policy, double first, double second)
    {
        var result = CuiHeadlessRenderer.Render($"""
            <Cui><Container Type="Canvas">
              <Container Type="Vertical Stack" Position="40, 50" Width="60" Height="60" OverlapEvent="{policy}" />
              <Container Type="Vertical Stack" Position="50, 50" Width="60" Height="60" />
            </Container></Cui>
            """);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        var root = Assert.IsType<CuiContainerControl>(result.Root);
        root.Measure(new Size(200, 150)); root.Arrange(new Rect(new Size(200, 150)));
        Assert.Equal(first, root.Layout.Children[0].Bounds.Width);
        Assert.Equal(second, root.Layout.Children[1].Bounds.Width);
    }

    [Fact]
    public void Canvas_clamps_padding_and_margin_on_the_live_item()
    {
        var result = CuiHeadlessRenderer.Render("""
            <Cui><Container Type="Canvas">
              <Container Type="Vertical Stack" Position="50, 50" Width="50" Height="50"
                Padding="10" MaxPadding="6" Margin="2" MinMargin="4" />
            </Container></Cui>
            """);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        var root = Assert.IsType<CuiContainerControl>(result.Root);
        root.Measure(new Size(200, 150)); root.Arrange(new Rect(new Size(200, 150)));
        var item = Assert.IsType<CuiContainerControl>(Assert.Single(root.AuthoredChildren));
        Assert.Equal(new Thickness(6), item.Padding);
        Assert.Equal(new Thickness(4), item.Margin);
    }
}
