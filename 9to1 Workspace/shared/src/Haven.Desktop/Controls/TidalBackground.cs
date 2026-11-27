using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using CakeOS.Cui.Themes;
using Haven.Core;
using Haven.Desktop.HavenUI.Tokens;
using Haven.Desktop.Services;

namespace Haven.Desktop.Controls;

/// <summary>
/// Manages the window background gradient that shifts colors based on the current mode.
/// The deliberate Glow tide runs only while its window is active and motion is enabled.
/// </summary>
public sealed class TidalBackground : IDisposable
{
    private readonly Window _window;
    private readonly LinearGradientBrush _brush;
    private readonly DispatcherTimer _animationTimer;
    private readonly MotionPreferencesService _motionPreferences;
    private readonly Func<bool> _reduceAnimations;
    private readonly GradientStop _stop1;
    private readonly GradientStop _stop2;
    private readonly GradientStop _stop3;
    private readonly GradientStop _stop4;

    private Color _targetColor1;
    private Color _targetColor2;
    private Color _targetColor3;
    private Color _targetColor4;

    private Color _currentColor1;
    private Color _currentColor2;
    private Color _currentColor3;
    private Color _currentColor4;
    private HavenSurface _surface = HavenSurface.Home;
    private HavenUiAppearance _appearance;
    private readonly bool _publishHavenPalette;
    private bool _animationPolicyEnabled;
    private bool _useStaticUnifiedWorkspaceFallback;
    private bool _unloaded;
    private bool _disposed;

    private double _tidalPhase = 0;
    private const double TidalSpeed = 0.002; // About one slow rise-and-fall every 52 seconds.
    private const double ColorTransitionSpeed = 0.10; // Responsive without snapping when the active App changes.

    public TidalBackground(Window window, HavenUiAppearance appearance = HavenUiAppearance.SuperDark,
        bool publishHavenPalette = true)
        : this(window, appearance, publishHavenPalette, () => MotionPreferencesService.Current.ReduceAnimations)
    {
    }

    internal TidalBackground(Window window, HavenUiAppearance appearance, bool publishHavenPalette,
        Func<bool> reduceAnimations)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));
        _reduceAnimations = reduceAnimations ?? throw new ArgumentNullException(nameof(reduceAnimations));
        _motionPreferences = MotionPreferencesService.Current;
        _appearance = appearance;
        _publishHavenPalette = publishHavenPalette;

        // The first frame must already use the requested Haven appearance. The
        // old white defaults visibly faded through a light theme on every launch.
        var initialPalette = SurfacePaletteCatalog.For(_surface, _appearance);
        _targetColor1 = initialPalette.TideBase;
        _targetColor2 = initialPalette.TideBase;
        _targetColor3 = initialPalette.TideColour;
        _targetColor4 = initialPalette.TideColour;

        // Create gradient stops
        _stop1 = new GradientStop(_targetColor1, 0);
        _stop2 = new GradientStop(_targetColor2, 0.24);
        _stop3 = new GradientStop(_targetColor3, 0.86);
        _stop4 = new GradientStop(_targetColor4, 1);

        // Initialize current colors
        _currentColor1 = _stop1.Color;
        _currentColor2 = _stop2.Color;
        _currentColor3 = _stop3.Color;
        _currentColor4 = _stop4.Color;

        // Create the gradient brush
        _brush = new LinearGradientBrush
        {
            // The supplied desktop compositions move from near-black at the
            // navigation edge into the active App colour across the workspace.
            StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
            GradientStops = new GradientStops { _stop1, _stop2, _stop3, _stop4 }
        };

        _window.Background = _brush;
        if (_publishHavenPalette)
            HavenUiResourceApplier.Apply(initialPalette);

        _animationTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _animationTimer.Tick += OnAnimationTick;
        _window.ActualThemeVariantChanged += OnActualThemeVariantChanged;
        _window.PropertyChanged += OnWindowPropertyChanged;
        // A Window is a visual root: Avalonia delivers Opened/Unloaded/Closed,
        // rather than the child-control attach/detach notifications.
        _window.Opened += OnWindowOpened;
        _window.Unloaded += OnWindowUnloaded;
        _window.Closed += OnWindowClosed;
        CuiThemeResourceApplier.PaletteChanged += OnAnimationPolicyChanged;
        _motionPreferences.Changed += OnAnimationPolicyChanged;
        RefreshAnimationState();
    }

    internal bool IsAnimating => _animationTimer.IsEnabled;

    // The mounted native Browse owner deliberately keeps its legacy Window fallback
    // static, including any exposed action-status strip. Its visible CUI material
    // keeps its own policy; standalone/loading callers retain the normal Glow tide.
    // A new window/background setup creates a fresh instance with the normal policy.
    internal void UseStaticUnifiedWorkspaceFallback()
    {
        if (_disposed || _useStaticUnifiedWorkspaceFallback) return;
        _useStaticUnifiedWorkspaceFallback = true;
        RefreshAnimationState();
    }

    private bool CanAnimate => !_disposed && !_unloaded && _animationPolicyEnabled
        && !_useStaticUnifiedWorkspaceFallback
        && _window.IsVisible && _window.IsActive && _window.WindowState != WindowState.Minimized;

    /// <summary>Sets the target colors for the given mode.</summary>
    public void SetSurface(HavenSurface surface)
    {
        if (_disposed) return;
        _surface = surface;
        ApplySurfacePalette();
    }

    /// <summary>Updates colours without changing the active App/surface.</summary>
    public void SetAppearance(HavenUiAppearance appearance)
    {
        if (_disposed) return;
        _appearance = appearance;
        ApplySurfacePalette();
    }

    private void ApplySurfacePalette()
    {
        if (_disposed) return;
        var palette = SurfacePaletteCatalog.For(_surface, _appearance);
        _targetColor1 = palette.TideBase;
        _targetColor2 = palette.TideBase;
        _targetColor3 = palette.TideColour;
        _targetColor4 = palette.TideColour;
        // The legacy app-wide HUI aliases can share brush instances with the
        // active CUI palette. The current CUI-owned MainWindow uses this class
        // only for its private tide gradient and leaves global palette authority
        // with CUI; older standalone HUI callers can retain the legacy publish.
        if (_publishHavenPalette)
            HavenUiResourceApplier.Apply(palette);
        RefreshAnimationState();
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs e) => ApplySurfacePalette();

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.IsActiveProperty || e.Property == Window.IsVisibleProperty
            || e.Property == Window.WindowStateProperty)
            RefreshAnimationState();
    }

    private void OnWindowOpened(object? sender, EventArgs e)
    {
        _unloaded = false;
        RefreshAnimationState();
    }

    private void OnWindowUnloaded(object? sender, RoutedEventArgs e)
    {
        _unloaded = true;
        _animationTimer.Stop();
    }

    private void OnWindowClosed(object? sender, EventArgs e) => Dispose();

    private void OnAnimationPolicyChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess()) RefreshAnimationState();
        else Dispatcher.UIThread.Post(RefreshAnimationState);
    }

    private bool IsMotionEnabled()
    {
        // The legacy theme projection maps Professional to Glow. Read the
        // canonical CUI policy instead, without changing either preference owner.
        var theme = _window.TryFindResource("CuiTheme", out var themeValue) && themeValue is CuiTheme resolved
            ? resolved : CuiSurfacePaletteCatalog.ActiveTheme;
        if (theme != CuiTheme.Glow || _reduceAnimations()
            || ResourceFlag("CuiReduceMotion") || ResourceFlag("CuiHighContrast"))
            return false;
        return !_window.TryFindResource("CuiMotionDurationScale", out var scaleValue)
            || scaleValue is not double scale || double.IsFinite(scale) && scale > 0;
    }

    private bool ResourceFlag(string key) =>
        _window.TryFindResource(key, out var value) && value is true;

    private void RefreshAnimationState()
    {
        if (_disposed) return;
        _animationPolicyEnabled = IsMotionEnabled();
        if (CanAnimate)
        {
            if (!_animationTimer.IsEnabled) _animationTimer.Start();
            return;
        }

        _animationTimer.Stop();
        // Static/inactive windows still receive the exact latest palette once;
        // they do not need a running timer to finish a colour transition.
        _currentColor1 = _targetColor1;
        _currentColor2 = _targetColor2;
        _currentColor3 = _targetColor3;
        _currentColor4 = _targetColor4;
        ApplyCurrentFrame();
    }

    private void OnAnimationTick(object? sender, EventArgs e) => AdvanceAnimationFrame();

    internal bool AdvanceAnimationFrame()
    {
        // A tick already queued when the window deactivates, closes, or adopts
        // the native workspace's static fallback cannot publish a future frame.
        if (!CanAnimate)
        {
            _animationTimer.Stop();
            return false;
        }

        _currentColor1 = LerpColor(_currentColor1, _targetColor1, ColorTransitionSpeed);
        _currentColor2 = LerpColor(_currentColor2, _targetColor2, ColorTransitionSpeed);
        _currentColor3 = LerpColor(_currentColor3, _targetColor3, ColorTransitionSpeed);
        _currentColor4 = LerpColor(_currentColor4, _targetColor4, ColorTransitionSpeed);

        _tidalPhase += TidalSpeed;
        if (_tidalPhase > Math.PI * 2) _tidalPhase -= Math.PI * 2;
        ApplyCurrentFrame();
        return true;
    }

    private void ApplyCurrentFrame()
    {
        var tidalOffset = Math.Sin(_tidalPhase) * 0.055;
        SetStop(_stop1, _currentColor1, 0);
        SetStop(_stop2, _currentColor2, Math.Clamp(0.24 + tidalOffset, 0, 1));
        SetStop(_stop3, _currentColor3, Math.Clamp(0.86 + tidalOffset, 0, 1));
        SetStop(_stop4, _currentColor4, 1);
    }

    private static void SetStop(GradientStop stop, Color colour, double offset)
    {
        if (stop.Color != colour) stop.Color = colour;
        if (stop.Offset != offset) stop.Offset = offset;
    }

    private static Color LerpColor(Color from, Color to, double t)
    {
        return Color.FromArgb(
            (byte)(from.A + (to.A - from.A) * t),
            (byte)(from.R + (to.R - from.R) * t),
            (byte)(from.G + (to.G - from.G) * t),
            (byte)(from.B + (to.B - from.B) * t));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _animationTimer.Stop();
        _animationTimer.Tick -= OnAnimationTick;
        _window.ActualThemeVariantChanged -= OnActualThemeVariantChanged;
        _window.PropertyChanged -= OnWindowPropertyChanged;
        _window.Opened -= OnWindowOpened;
        _window.Unloaded -= OnWindowUnloaded;
        _window.Closed -= OnWindowClosed;
        CuiThemeResourceApplier.PaletteChanged -= OnAnimationPolicyChanged;
        _motionPreferences.Changed -= OnAnimationPolicyChanged;
    }
}
