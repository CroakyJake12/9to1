using Haven.Desktop.Views.Pages.Games;
using Xunit;

namespace Haven.Desktop.Tests;

/// <summary>Games V3.1 §4 snapping: independent per-mode enable/increment,
/// finite-positive validation with last-valid retention, delta quantisation
/// with ties away from zero, and disabled configurations passing through.</summary>
public sealed class GamesSnapSettingsTests
{
    [Fact]
    public void DefaultsDisabledWithReferenceIncrements()
    {
        var snap = new GamesSnapSettings();
        Assert.False(snap.MoveEnabled);
        Assert.False(snap.RotateEnabled);
        Assert.False(snap.ScaleEnabled);
        Assert.Equal(1, snap.MoveIncrement);
        Assert.Equal(15, snap.RotateIncrement);
        Assert.Equal(0.1, snap.ScaleIncrement);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void InvalidIncrementsRejectedAndLastValidRetained(double value)
    {
        var snap = new GamesSnapSettings();
        Assert.True(snap.TrySetMoveIncrement(2.5));
        Assert.False(snap.TrySetMoveIncrement(value));
        Assert.Equal(2.5, snap.MoveIncrement);
        Assert.False(snap.TrySetRotateIncrement(value));
        Assert.Equal(15, snap.RotateIncrement);
        Assert.False(snap.TrySetScaleIncrement(value));
        Assert.Equal(0.1, snap.ScaleIncrement);
    }

    [Fact]
    public void QuantizeRoundsTiesAwayFromZero()
    {
        Assert.Equal(2.5, GamesSnapSettings.Quantize(2.25, 0.5), 9);
        Assert.Equal(-2.5, GamesSnapSettings.Quantize(-2.25, 0.5), 9);
        Assert.Equal(0, GamesSnapSettings.Quantize(0.24, 0.5), 9);
        Assert.Equal(45, GamesSnapSettings.Quantize(40, 15), 9);
    }

    [Fact]
    public void DisabledConfigurationPassesDeltaThrough()
    {
        var snap = new GamesSnapSettings();
        Assert.Equal(12.34, snap.QuantizeRotateDelta(12.34), 9);
        var moved = snap.QuantizeMoveDelta(new System.Numerics.Vector3(1.3f, 2.7f, 0));
        Assert.Equal(new System.Numerics.Vector3(1.3f, 2.7f, 0), moved);
    }

    [Fact]
    public void EnabledConfigurationQuantizesEachModeIndependently()
    {
        var snap = new GamesSnapSettings();
        snap.SetMoveEnabled(true);
        snap.SetRotateEnabled(true);
        Assert.True(snap.TrySetMoveIncrement(0.5));
        var moved = snap.QuantizeMoveDelta(new System.Numerics.Vector3(1.3f, 2.7f, 9f));
        Assert.Equal(new System.Numerics.Vector3(1.5f, 2.5f, 9f), moved);
        Assert.Equal(45, snap.QuantizeRotateDelta(40), 9);
        // Scale still disabled: multiplier untouched.
        Assert.Equal(1.37, snap.QuantizeScaleMultiplier(1.37), 9);
        snap.SetScaleEnabled(true);
        Assert.Equal(1.4, snap.QuantizeScaleMultiplier(1.37), 9);
        Assert.Equal(0.0001, snap.QuantizeScaleMultiplier(0.01), 9);
    }

    [Fact]
    public void RestoreIgnoresInvalidPersistedIncrements()
    {
        var snap = new GamesSnapSettings();
        snap.Restore(true, -3, false, 30, null, double.NaN);
        Assert.True(snap.MoveEnabled);
        Assert.Equal(1, snap.MoveIncrement);
        Assert.Equal(30, snap.RotateIncrement);
        Assert.Equal(0.1, snap.ScaleIncrement);
    }
}
