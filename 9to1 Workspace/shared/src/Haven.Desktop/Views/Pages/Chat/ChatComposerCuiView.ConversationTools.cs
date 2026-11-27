using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using PopupPositioning = Avalonia.Controls.Primitives.PopupPositioning;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class ChatComposerCuiView
{
    private const string OptionsViewportSource = "Conversation options viewport";
    private Control? _externalOptionsAnchor;
    private Func<Rect?>? _externalOptionsWorkspace;
    private Action? _refitExternalOptions;
    private Func<Control?>? _floatingOptionsAnchor;
    private Func<Rect?>? _floatingOptionsWorkspace;
    private Action? _beforeFloatingOptionsOpen;

    internal void ConfigureFloatingOptionsAnchor(Func<Control?>? anchor, Func<Rect?>? workspace, Action? beforeOpen = null)
    {
        _floatingOptionsAnchor = anchor;
        _floatingOptionsWorkspace = workspace;
        _beforeFloatingOptionsOpen = beforeOpen;
    }

    internal async ValueTask OpenOptionsFromAsync(Control anchor, Func<Rect?> workspace)
    {
        if (_closing || !_bindings.Source.HasSettings)
            throw new InvalidOperationException("Conversation options are unavailable for this source.");
        _externalOptionsAnchor = anchor;
        _externalOptionsWorkspace = workspace;
        try { await _bindings.DispatchAsync("composer.settings", null); }
        finally
        {
            if (_optionsPopup is null)
            {
                _externalOptionsAnchor = null;
                _externalOptionsWorkspace = null;
                _refitExternalOptions = null;
            }
        }
    }

    internal void RefitExternalOptions() => _refitExternalOptions?.Invoke();

    private static bool FitExternalOptions(Popup popup, Control panel, Control anchor,
        TopLevel owner, Func<Rect?>? readWorkspace)
    {
        if (readWorkspace?.Invoke() is not { } workspace || anchor.TranslatePoint(default, owner) is not { } origin) return false;
        var scale = CuiInterfaceScale.For(anchor);
        var gap = 8 * scale;
        var horizontal = CuiInterfaceScale.LogicalWidth(workspace.Width, scale) < 620 ||
            CuiInterfaceScale.LogicalWidth(workspace.Height, scale) < 150;
        var width = Math.Max(1, Math.Min(340 * scale, workspace.Width - (horizontal ? 0 : anchor.Bounds.Width + gap)));
        var left = horizontal ? workspace.Right - width : workspace.Right - anchor.Bounds.Width - gap - width;
        var top = workspace.Top + (horizontal ? anchor.Bounds.Height + gap : 0);
        popup.Placement = PlacementMode.AnchorAndGravity;
        popup.PlacementAnchor = PopupPositioning.PopupAnchor.TopLeft;
        popup.PlacementGravity = PopupPositioning.PopupGravity.BottomRight;
        popup.PlacementConstraintAdjustment = PopupPositioning.PopupPositionerConstraintAdjustment.None;
        popup.HorizontalOffset = Math.Max(workspace.Left, left) - origin.X;
        popup.VerticalOffset = top - origin.Y;
        // The CUI store owns projected metrics. These viewport constraints are already physical;
        // a native local write would lose to the authored metric and could clip a narrow workspace.
        CuiPropertyPresentation.Set(panel, "Width", width, CuiPropertyLevel.Overlay, OptionsViewportSource);
        CuiPropertyPresentation.Set(panel, "MaxWidth", width, CuiPropertyLevel.Overlay, OptionsViewportSource);
        CuiPropertyPresentation.Set(panel, "MaxHeight", Math.Max(1, workspace.Bottom - top), CuiPropertyLevel.Overlay, OptionsViewportSource);
        return true;
    }
}
