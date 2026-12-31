using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class ChatComposerCuiView
{
    private readonly DispatcherTimer _layoutClock = new(DispatcherPriority.Render)
        { Interval = TimeSpan.FromMilliseconds(16) };
    private Control? _draftRegion, _leading, _trailing, _format, _emoji;
    private double _restLeft;
    private double _lastToolOpacity = -1;
    private bool _motionConnected, _targetExpanded;
    private double _progress, _startProgress;
    private long _started;
    private double _durationMs;
    private Thickness? _appliedInsets;

    private void ConnectComposerMotion()
    {
        if (_motionConnected || _closing || _host.Content is not Visual root) return;
        foreach (var item in root.GetVisualDescendants().OfType<Control>())
        {
            switch (AutomationProperties.GetAutomationId(item))
            {
                case "input-column": _draftRegion = item; break;
                case "left-controls": _leading = item; break;
                case "format-button": _format = item; break;
                case "emoji-button": _emoji = item; break;
                case "right-controls": _trailing = item; break;
            }
        }
        if (_draftRegion is null || _leading is null || _trailing is null) return;
        // Once the editor expands, its action strip can move under a
        // stationary pointer. Flipped hints must clear the entire draft row.
        CuiToolTips.KeepClear(_leading, _draftRegion);
        CuiToolTips.KeepClear(_trailing, _draftRegion);
        _motionConnected = true;
        _restLeft = _bindings.Source.HasAdd ? _bindings.ControlSize : 0;
        _leading.SizeChanged += ControlsMeasured;
        _trailing.SizeChanged += ControlsMeasured;
        _layoutClock.Tick += AdvanceComposerMotion;
        _bindings.PropertyChanged += ObserveComposerState;
        _targetExpanded = _bindings.IsLayoutExpanded;
        _progress = _targetExpanded ? 1 : 0;
        ApplyComposerFrame();
    }

    private void ControlsMeasured(object? sender, SizeChangedEventArgs args) => ApplyComposerFrame();

    private void ObserveComposerState(object? sender, PropertyChangedEventArgs args)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ObserveComposerState(sender, args));
            return;
        }
        if (_closing || !_motionConnected) return;
        var expanded = _bindings.IsLayoutExpanded;
        if (expanded == _targetExpanded) return;
        _targetExpanded = expanded;
        // Only an actual change of state starts motion. More text, resizing,
        // streamed tokens and attachment updates never restart the animation.
        var scale = this.TryFindResource("CuiMotionDurationScale", out var raw) && raw is double speed ? speed : 1;
        var motion = IsEffectivelyVisible && this.IsAttachedToVisualTree() && !_bindings.Source.IsAttachOpen &&
            !Services.MotionPreferencesService.Current.ReduceAnimations && scale > 0 &&
            !(this.TryFindResource("CuiReduceMotion", out var reduced) && reduced is true) &&
            !(this.TryFindResource("CuiHighContrast", out var contrast) && contrast is true);
        var distance = Math.Abs((expanded ? 1 : 0) - _progress);
        if (!motion || distance < .01) { StopComposerMotion(); return; }
        _startProgress = _progress;
        _started = Stopwatch.GetTimestamp();
        _durationMs = Math.Clamp(CuiMotion.Standard.TotalMilliseconds * scale, 130, 260) * Math.Sqrt(distance);
        _layoutClock.Start();
    }

    private void AdvanceComposerMotion(object? sender, EventArgs args)
    {
        if (_closing || !this.IsAttachedToVisualTree() || _bindings.Source.IsAttachOpen ||
            Services.MotionPreferencesService.Current.ReduceAnimations)
        {
            StopComposerMotion();
            return;
        }
        var t = Math.Clamp(Stopwatch.GetElapsedTime(_started).TotalMilliseconds / _durationMs, 0, 1);
        var eased = t * t * (3 - 2 * t);
        _progress = _startProgress + ((_targetExpanded ? 1 : 0) - _startProgress) * eased;
        if (t >= 1) _layoutClock.Stop();
        ApplyComposerFrame();
    }

    internal void StopComposerMotion()
    {
        _layoutClock.Stop();
        _progress = _targetExpanded ? 1 : 0;
        ApplyComposerFrame();
    }

    private void ApplyComposerFrame()
    {
        if (_closing || _draftRegion is null || _leading is null || _trailing is null || Bounds.Width <= 0) return;
        var scale = CuiInterfaceScale.For(_host);
        // Revealing Aa and emoji must not push the caret sideways on the
        // first frame. Animate from the true collapsed left-hand clearance.
        if (!_targetExpanded && _leading.Bounds.Width > 0 && _format?.IsVisible != true)
            _restLeft = _leading.Bounds.Width / scale;
        var left = _restLeft;
        var right = _trailing.Bounds.Width / scale;
        var reveal = Math.Clamp((_progress - .58) / .42, 0, 1);
        if (_lastToolOpacity != reveal)
        {
            _lastToolOpacity = reveal;
            FadeTool(_format);
            FadeTool(_emoji);
        }
        void FadeTool(Control? button)
        {
            if (button is null) return;
            if (reveal < 1)
                CuiPropertyPresentation.Set(button, "Opacity", reveal, CuiPropertyLevel.Overlay, "Composer tools");
            else
                CuiPropertyPresentation.Remove(button, "Opacity", CuiPropertyLevel.Overlay, "Composer tools");
        }
        // Never let the controls invade a very narrow typing area.
        var expansion = Bounds.Width / scale - left - right < 104 ? 1 : _progress;
        var insets = _bindings.EditorInsets(expansion, left, right);
        if (_appliedInsets == insets) return;
        _appliedInsets = insets;
        CuiPropertyPresentation.Set(_draftRegion, "Margin", insets, CuiPropertyLevel.Overlay, "Composer state");
    }
}
