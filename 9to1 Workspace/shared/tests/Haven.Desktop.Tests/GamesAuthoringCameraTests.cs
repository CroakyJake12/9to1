using Avalonia;
using Haven.Application.Games;
using Haven.Desktop.Views.Pages.Games;

namespace Haven.Desktop.Tests;

public sealed class GamesAuthoringCameraTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void Toolbar_zoom_at_the_admitted_offset_boundary_stays_usable_in_both_directions(int sign)
    {
        var current = new GodotAuthoringCamera(new(sign * 1_000_000, -sign * 1_000_000), 1);
        var canvas = new Size(640, 360);

        // This ordinary toolbar step previously produced an offset beyond the
        // codec's limit, retiring the renderer and retaining a poisoned camera.
        var zoomed = GamesWorkspacePage.CalculateAuthoringZoom(current, canvas, 1.25);
        Assert.Equal(1.25, zoomed.Zoom);
        Assert.Equal(new GodotAuthoringVector(sign * 1_000_000, -sign * 1_000_000), zoomed.Offset);
        var returned = GamesWorkspacePage.CalculateAuthoringZoom(zoomed, canvas, .8);
        Assert.Equal(1, returned.Zoom);
        Assert.InRange(returned.Offset.X, -999_999.999, 999_999.999);
        Assert.InRange(returned.Offset.Y, -999_999.999, 999_999.999);
        Assert.Equal(1, current.Zoom);
        Assert.Equal(new GodotAuthoringVector(sign * 1_000_000, -sign * 1_000_000), current.Offset);
    }

    [Fact]
    public void Ordinary_toolbar_zoom_retains_the_world_point_beneath_the_canvas_center()
    {
        var current = new GodotAuthoringCamera(new(24, -18), 2);
        var canvas = new Size(640, 360);
        var zoomed = GamesWorkspacePage.CalculateAuthoringZoom(current, canvas, 1.25);

        Assert.Equal(2.5, zoomed.Zoom);
        Assert.Equal((320 - current.Offset.X) / current.Zoom, (320 - zoomed.Offset.X) / zoomed.Zoom, 12);
        Assert.Equal((180 - current.Offset.Y) / current.Zoom, (180 - zoomed.Offset.Y) / zoomed.Zoom, 12);
    }

    [Theory]
    [InlineData(.01, .8)]
    [InlineData(100, 1.25)]
    public void Reaching_a_zoom_limit_does_not_drift_the_camera(double zoom, double factor)
    {
        var current = new GodotAuthoringCamera(new(31, -17), zoom);
        Assert.Equal(current, GamesWorkspacePage.CalculateAuthoringZoom(current, new(640, 360), factor));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void An_invalid_factor_cannot_produce_a_replacement_camera(double factor)
    {
        var current = new GodotAuthoringCamera(new(24, -18), 2);
        Assert.Throws<InvalidDataException>(() => GamesWorkspacePage.CalculateAuthoringZoom(current, new(640, 360), factor));
        Assert.Equal(new GodotAuthoringCamera(new(24, -18), 2), current);
    }
}
