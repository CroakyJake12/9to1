using System.Numerics;

namespace Haven.Desktop.Views.Pages.Games;

/// <summary>Per-mode transform snapping configuration (Games V3.1 §4).
/// Move, Rotate and Scale each keep an independent enable state and
/// increment. A disabled configuration quantises nothing and retains its
/// increment. Increments must be finite and positive; invalid commits are
/// rejected and the last valid value is retained.</summary>
internal sealed class GamesSnapSettings
{
    public const double DefaultMoveIncrement = 1;
    public const double DefaultRotateIncrement = 15;
    public const double DefaultScaleIncrement = 0.1;

    public bool MoveEnabled { get; private set; }
    public double MoveIncrement { get; private set; } = DefaultMoveIncrement;
    public bool RotateEnabled { get; private set; }
    public double RotateIncrement { get; private set; } = DefaultRotateIncrement;
    public bool ScaleEnabled { get; private set; }
    public double ScaleIncrement { get; private set; } = DefaultScaleIncrement;

    public static bool IsValidIncrement(double value) => double.IsFinite(value) && value > 0;

    public bool TrySetMoveIncrement(double value)
    {
        if (!IsValidIncrement(value)) return false;
        MoveIncrement = value; return true;
    }

    public bool TrySetRotateIncrement(double value)
    {
        if (!IsValidIncrement(value)) return false;
        RotateIncrement = value; return true;
    }

    public bool TrySetScaleIncrement(double value)
    {
        if (!IsValidIncrement(value)) return false;
        ScaleIncrement = value; return true;
    }

    public void SetMoveEnabled(bool enabled) => MoveEnabled = enabled;
    public void SetRotateEnabled(bool enabled) => RotateEnabled = enabled;
    public void SetScaleEnabled(bool enabled) => ScaleEnabled = enabled;

    /// <summary>Records restored from editor preferences; missing or invalid
    /// values keep defaults (validation happens at preference load too).</summary>
    public void Restore(bool? moveEnabled, double? moveIncrement, bool? rotateEnabled, double? rotateIncrement,
        bool? scaleEnabled, double? scaleIncrement)
    {
        if (moveEnabled is { } m) MoveEnabled = m;
        if (moveIncrement is { } mi && IsValidIncrement(mi)) MoveIncrement = mi;
        if (rotateEnabled is { } r) RotateEnabled = r;
        if (rotateIncrement is { } ri && IsValidIncrement(ri)) RotateIncrement = ri;
        if (scaleEnabled is { } s) ScaleEnabled = s;
        if (scaleIncrement is { } si && IsValidIncrement(si)) ScaleIncrement = si;
    }

    public static double Quantize(double delta, double increment) =>
        Math.Round(delta / increment, MidpointRounding.AwayFromZero) * increment;

    public Vector3 QuantizeMoveDelta(Vector3 delta) => MoveEnabled
        ? new Vector3((float)Quantize(delta.X, MoveIncrement), (float)Quantize(delta.Y, MoveIncrement), (float)Quantize(delta.Z, MoveIncrement))
        : delta;

    public double QuantizeRotateDelta(double degrees) => RotateEnabled ? Quantize(degrees, RotateIncrement) : degrees;

    /// <summary>Quantises the scale-factor delta from the original (1.0)
    /// transformation, keeping the multiplier strictly positive.</summary>
    public double QuantizeScaleMultiplier(double multiplier)
    {
        if (!ScaleEnabled || !double.IsFinite(multiplier)) return multiplier;
        var delta = Quantize(multiplier - 1, ScaleIncrement);
        return Math.Max(1 + delta, 0.0001);
    }
}
