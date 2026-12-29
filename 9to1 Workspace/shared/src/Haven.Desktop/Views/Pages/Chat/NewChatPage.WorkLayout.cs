using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.UI;
using HContainer = Haven.UI.Components.Container;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class NewChatPage
{
    // Only the floating Work consumer opts into this native sizing contract.
    // The same conversation, transcript, composer, recovery and approval
    // controls remain mounted. Ordinary Spaces Chat measures as before.
    private HContainer? _workFooter, _workWorkspace, _workConversationBody;
    private (double Width, double Height, double Preferred, double TranscriptFloor)? _workMeasureBudget;
    private bool _workMeasureSubscribed, _workMeasureInProgress, _workMeasureQueued;
    private long _workMeasureGeneration;

    internal void ConfigureWorkComposer(string placeholder)
    {
        _scene.ConfigureFloatingWork(placeholder);
        var containers = _scene.Root.DescendantsAndSelf().OfType<HContainer>().ToArray();
        _workFooter = containers.Single(node => node.Name == "Footer");
        _workWorkspace = containers.Single(node => node.Name == "Workspace");
        _workConversationBody = containers.Single(node => node.Name == "ConversationBody");
    }

    internal void SetWorkMeasureBudget(double width, double height, double preferred, double transcriptFloor)
    {
        if (!double.IsFinite(width) || width <= 0 || !double.IsFinite(height) || height <= 0 ||
            !double.IsFinite(preferred) || preferred <= 0 || !double.IsFinite(transcriptFloor) || transcriptFloor <= 0)
            return;
        if (!_workMeasureSubscribed)
        {
            _workMeasureSubscribed = true;
            _workMeasureGeneration++;
            Scene.NativeMeasureDemandInvalidated += RequestWorkMeasure;
        }
        var budget = (width, height, preferred, transcriptFloor);
        if (_workMeasureBudget == budget) return;
        _workMeasureBudget = budget;
        InvalidateMeasure();
    }

    private void RequestWorkMeasure()
    {
        // A real native child becoming visible or changing intrinsic demand
        // can leave the fixed scene DesiredSize unchanged. One queued parent
        // measure for that original Work page is sufficient; never measure
        // from this notification or while its own finite probe is active.
        if (!_workMeasureSubscribed || _workMeasureInProgress || _workMeasureQueued ||
            _disposed || _originalWork.IsRetiring || !IsEffectivelyVisible || !this.IsAttachedToVisualTree()) return;
        _workMeasureQueued = true;
        var generation = _workMeasureGeneration;
        Dispatcher.UIThread.Post(() =>
        {
            if (generation != _workMeasureGeneration) return;
            _workMeasureQueued = false;
            if (_workMeasureSubscribed && !_workMeasureInProgress && !_disposed && !_originalWork.IsRetiring &&
                IsEffectivelyVisible && this.IsAttachedToVisualTree()) InvalidateMeasure();
        }, DispatcherPriority.Loaded);
    }

    internal void UnbindWorkMeasureBudget()
    {
        if (!_workMeasureSubscribed) return;
        Scene.NativeMeasureDemandInvalidated -= RequestWorkMeasure;
        _workMeasureSubscribed = false;
        _workMeasureBudget = null;
        _workMeasureGeneration++;
        _workMeasureQueued = false;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (!_workMeasureSubscribed) return base.MeasureOverride(availableSize);
        _workMeasureInProgress = true;
        try { return MeasureWorkPage(availableSize); }
        finally { _workMeasureInProgress = false; }
    }

    private Size MeasureWorkPage(Size availableSize)
    {
        if (_workFooter is not { } footer || _workWorkspace is not { } workspace ||
            _workConversationBody is not { } body)
            return base.MeasureOverride(availableSize);
        if (_workMeasureBudget is not { } budget)
            return default;

        // A native scroll viewport can offer an unbounded stacking axis. The
        // retained CHAT scene and transcript must NEVER receive that measure.
        // Probe the real current scene once with the actual finite host budget
        // and the actual offered width, then measure the same page normally at
        // its complete finite demand. No layout-updated or arranged-size loop.
        var width = double.IsFinite(availableSize.Width) ? Math.Min(budget.Width, availableSize.Width) : budget.Width;
        if (width <= 0) return default;
        var probe = new Size(width, budget.Height);
        Scene.Measure(probe);
        if (_inlinePermissionCard.IsVisible)
            _inlinePermissionCard.Measure(probe);

        var viewport = new HavenSize(probe.Width, probe.Height);
        var footerWidth = Math.Min(probe.Width, footer.DesiredSize.Width);
        var footerPadding = footer.GetValue(HavenProperties.Padding);
        var innerWidth = Math.Max(0, footerWidth - Resolve(footerPadding.Left, footerWidth, viewport)
            - Resolve(footerPadding.Right, footerWidth, viewport));
        var children = footer.Children.Where(child => child.IsIncluded &&
            child.GetValue(HavenProperties.Visibility) != HavenVisibility.Collapsed &&
            child.GetValue(HavenProperties.LayoutParticipation) == HavenLayoutParticipation.Flow).ToArray();
        // Footer.DesiredSize itself can be clipped by a finite grid track.
        // Its actual participating children's measured demand is the source.
        var footerHeight = VerticalInsets(footerPadding, probe.Height, viewport)
            + Resolve(footer.GetValue(HavenProperties.Gap), innerWidth, viewport) * Math.Max(0, children.Length - 1);
        foreach (var child in children)
        {
            var height = child.DesiredSize.Height;
            if (ReferenceEquals(child, _scene.ComposerHost))
                height = Math.Max(height, ReadNativeStackDemand(_scene.ComposerView, "composer-body"));
            else if (ReferenceEquals(child, _scene.RecoveryHost))
                height = Math.Max(height, ReadNativeStackDemand(_scene.RecoveryView, "recovery-surface"));
            footerHeight += height + VerticalInsets(child.GetValue(HavenProperties.Margin), probe.Height, viewport);
        }
        footerHeight += VerticalInsets(footer.GetValue(HavenProperties.Margin), probe.Height, viewport);

        // The actual authored Workspace and ConversationBody grid tracks
        // retain their gaps even when the top/transcript row is empty. Use
        // these exact retained values, not an estimated composer allowance.
        var sceneHeight = footerHeight + GridVerticalFrame(workspace, viewport) + GridVerticalFrame(body, viewport);
        var preferred = HasStarted || IsSending ? budget.Preferred : 0;
        // Retain the established started target whenever it leaves reading
        // room. The existing started floor also keeps a finite, usable
        // transcript viewport if the complete footer grows. The outer Work
        // body can scroll only when this real total exceeds its own cap.
        if (_scene.ConversationViewport.IsIncluded)
            sceneHeight += budget.TranscriptFloor;
        var required = Math.Max(sceneHeight, preferred);
        if (_inlinePermissionCard.IsVisible)
            required = Math.Max(required, Math.Max(_inlinePermissionCard.DesiredSize.Height,
                ReadNativeStackDemand(_inlinePermissionCard, null)));
        if (!double.IsFinite(required) || required <= 0)
            return base.MeasureOverride(probe);
        return base.MeasureOverride(new Size(width, required));
    }

    private static double GridVerticalFrame(HContainer grid, HavenSize viewport)
    {
        var padding = grid.GetValue(HavenProperties.Padding);
        var gapWidth = Math.Max(0, viewport.Width - Resolve(padding.Left, viewport.Width, viewport)
            - Resolve(padding.Right, viewport.Width, viewport));
        return VerticalInsets(padding, viewport.Height, viewport)
            + VerticalInsets(grid.GetValue(HavenProperties.Margin), viewport.Height, viewport)
            + Resolve(grid.GetValue(HavenProperties.Gap), gapWidth, viewport) * Math.Max(0, grid.RowTracks.Count - 1);
    }

    private static double VerticalInsets(HavenThickness value, double parentHeight, HavenSize viewport) =>
        Resolve(value.Top, parentHeight, viewport) + Resolve(value.Bottom, parentHeight, viewport);

    private static double Resolve(HavenLength value, double parentExtent, HavenSize viewport)
    {
        var resolved = value.Resolve(parentExtent, viewport);
        return double.IsFinite(resolved) ? resolved : 0;
    }

    private static double VerticalInsets(Thickness value) => value.Top + value.Bottom;

    private static double ReadNativeStackDemand(Control owner, string? authoredBody)
    {
        // The existing native CUI vertical stack already measures its visible
        // cells at their natural height, under the offered width. Reuse those
        // finite desired heights, even when the parent native control's
        // overall DesiredSize was capped by the probe. Never measure the
        // composer, permission card or any subtree again with Infinity.
        var body = owner.GetVisualDescendants().OfType<CuiContainerControl>().FirstOrDefault(control =>
            control.IsEffectivelyVisible && control.Layout is StackPanel { Orientation: Avalonia.Layout.Orientation.Vertical } &&
            (authoredBody is not null ? control.Name == authoredBody :
                control.GetVisualDescendants().OfType<CuiContainerControl>().Any(item =>
                    (item.Name is "permission-card" or "question-card") && item.IsEffectivelyVisible)));
        if (body?.Layout is not StackPanel stack) return owner.DesiredSize.Height;
        var cells = stack.Children.Where(cell => cell.IsVisible).ToArray();
        var desired = cells.Sum(cell => cell.DesiredSize.Height)
            + stack.Spacing * Math.Max(0, cells.Length - 1) + VerticalInsets(stack.Margin);
        // Include only the actual enclosing layout decoration; portaled
        // menus and overlay controls never increase the in-flow body demand.
        foreach (var visual in stack.GetVisualAncestors())
        {
            if (visual is Control control) desired += VerticalInsets(control.Margin);
            if (visual is Border border)
                desired += VerticalInsets(border.Padding) + VerticalInsets(border.BorderThickness);
            else if (visual is ContentPresenter presenter)
                desired += VerticalInsets(presenter.Padding) + VerticalInsets(presenter.BorderThickness);
            if (ReferenceEquals(visual, owner)) return Math.Max(owner.DesiredSize.Height, desired);
        }
        return owner.DesiredSize.Height;
    }

    // The existing shared composer still owns the portal, draft, actions and
    // focus. Work supplies only its exact current native workspace geometry.
    private Func<Control, Rect?>? _workOptionsWorkspace;
    private (long Generation, Rect Workspace, Rect Opener)? _workOptionsGeometry;

    internal void BindWorkOptionsWorkspace(Func<Control, Rect?> workspace)
    {
        _workOptionsWorkspace = workspace;
        _workOptionsGeometry = null;
        _scene.ComposerView.ConfigureFloatingOptionsAnchor(FindWorkOptionsOpener, () =>
            FindWorkOptionsOpener() is { } opener ? _workOptionsWorkspace?.Invoke(opener) : null);
    }

    private Control? FindWorkOptionsOpener() => _scene.ComposerView.GetVisualDescendants().OfType<Button>()
        .FirstOrDefault(button => button.IsEffectivelyVisible &&
            AutomationProperties.GetAutomationId(button) is "permissions-button" or "settings-button");

    internal void ObserveWorkOptionsPlacement()
    {
        if (_workOptionsWorkspace is null) return;
        var composer = _scene.ComposerView;
        if (composer.OptionsPopup is not { IsOpen: true })
        {
            _workOptionsGeometry = null;
            return;
        }

        var opener = FindWorkOptionsOpener();
        if (opener is null || _workOptionsWorkspace(opener) is not { } workspace ||
            TopLevel.GetTopLevel(opener) is not { } root ||
            opener.TranslatePoint(default, root) is not { } point)
        {
            _workOptionsGeometry = null;
            composer.Bindings.DismissOptions();
            return;
        }

        var geometry = (composer.Bindings.OptionsGeneration, workspace, new Rect(point, opener.Bounds.Size));
        if (_workOptionsGeometry == geometry) return;
        _workOptionsGeometry = geometry;
        // Refit only on a new opening or actual native owner geometry change.
        // No composer state publication or measure loop.
        composer.RefitExternalOptions();
    }

    internal void UnbindWorkOptionsWorkspace()
    {
        if (_workOptionsWorkspace is null) return;
        _workOptionsWorkspace = null;
        _workOptionsGeometry = null;
        // Normal original close/drain still owns dismissal/settlement.
        _scene.ComposerView.ConfigureFloatingOptionsAnchor(null, null);
    }
}
