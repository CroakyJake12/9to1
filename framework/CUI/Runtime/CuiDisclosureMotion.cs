using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui.Themes;

namespace CakeOS.Cui.Runtime;

/// <summary>One interruptible opening fraction for a CUI drawer or sidebar.
/// Changes only the presentation. The owner always decides input and visibility.</summary>
public sealed class CuiDisclosureMotion(Control owner, CuiThemePreferenceContext? theme, Action repaint) : IDisposable
{
    private double _start;
    private double _target;
    private TimeSpan? _began;
    private int _version;
    private bool _initialised, _disposed;
    public double Fraction { get; private set; }
    public bool IsShowing => Fraction > 0 || _target > 0;
    public bool IsMoving => Fraction != _target;

    private double Duration
    {
        get
        {
            var current = theme?.Current;
            if (current is null || current.Accessibility.HighContrast || current.Accessibility.ReduceMotion ||
                !owner.IsEffectivelyVisible) return 0;
            return 170 * current.Accessibility.EffectiveMotionScale(current.Theme.Expression.MotionDurationScale);
        }
    }

    // The caller publishes the first frame as part of its ordinary state update.
    public void Set(bool open, bool animate = true)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_disposed) return;
        double target = open ? 1 : 0;
        if (!_initialised || !animate || Duration <= 0 || TopLevel.GetTopLevel(owner) is not { } top)
        {
            _initialised = true;
            _version++;
            _target = Fraction = target;
            return;
        }
        if (target == _target) return;
        var version = ++_version;
        _target = target;
        _start = Fraction;
        _began = null;
        if (IsMoving) top.RequestAnimationFrame(Frame);

        void Frame(TimeSpan now)
        {
            if (version != _version || _disposed) return;
            var duration = Duration * Math.Abs(_target - _start);
            if (duration <= 0 || !ReferenceEquals(TopLevel.GetTopLevel(owner), top))
            {
                Fraction = _target;
                repaint();
                return;
            }
            _began ??= now;
            var time = Math.Clamp((now - _began.Value).TotalMilliseconds / duration, 0, 1);
            // A reversal starts from the actual rendered position without a jump.
            Fraction = time >= 1 ? _target : _target + (_start - _target) * Math.Pow(1 - time, 3);
            repaint();
            if (version == _version && !_disposed && IsMoving) top.RequestAnimationFrame(Frame);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _version++;
    }
}
