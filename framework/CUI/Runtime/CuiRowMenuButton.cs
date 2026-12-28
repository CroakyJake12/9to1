using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace CakeOS.Cui.Runtime;

/// <summary>Reveal a row's contextual menu trigger without relayout. The same
/// authored menu serves a click, keyboard invocation or a context request.</summary>
public sealed class CuiRowMenuButton : Button
{
    /// <summary>Message actions can appear without tinting the whole transcript row.</summary>
    public bool HighlightRow { get; init; } = true;
    /// <summary>Show neighbouring metadata with the action on message hover.</summary>
    public bool RevealActionGroup { get; init; }
    private CuiContainerControl? _actions;
    private CuiContainerControl? _row;
    protected override Type StyleKeyOverride => typeof(Button);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        var parent = this.GetVisualAncestors().OfType<CuiContainerControl>().FirstOrDefault();
        _actions = RevealActionGroup ? parent : null;
        _row = _actions?.GetVisualAncestors().OfType<CuiContainerControl>().FirstOrDefault() ?? parent;
        if (_row is not null) _row.PropertyChanged += OnPresentation;
        if (ContextMenu is { } menu) menu.PropertyChanged += OnPresentation;
        UpdateVisibility();
    }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_row is not null) _row.PropertyChanged -= OnPresentation;
        if (ContextMenu is { } menu) menu.PropertyChanged -= OnPresentation;
        if (_actions is not null)
            CuiPropertyPresentation.Remove(_actions, "Opacity", CuiPropertyLevel.Overlay, "Row menu disclosure");
        _actions = null;
        _row = null;
        base.OnDetachedFromVisualTree(e);
    }
    private void OnPresentation(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property.Name is "IsPointerOver" or "IsKeyboardFocusWithin" or "IsOpen") UpdateVisibility();
    }
    private void UpdateVisibility()
    {
        var show = OperatingSystem.IsAndroid() || OperatingSystem.IsIOS() || _row is null ||
            _row.IsPointerOver || _row.IsKeyboardFocusWithin || ContextMenu?.IsOpen == true;
        if (HighlightRow && _row is not null)
        {
            if (show && _row.TryFindResource("CuiButtonHoverBrush", out var hover))
                CuiPropertyPresentation.Set(_row, "Background", hover, CuiPropertyLevel.Overlay, "Row menu highlight");
            else CuiPropertyPresentation.Remove(_row, "Background", CuiPropertyLevel.Overlay, "Row menu highlight");
        }
        CuiPropertyPresentation.Set((Control?)_actions ?? this, "Opacity", show ? 1d : 0d, CuiPropertyLevel.Overlay, "Row menu disclosure");
    }

    protected override void OnClick()
    {
        base.OnClick();
        if (IsEffectivelyEnabled && ContextMenu is { IsOpen: false } menu) menu.Open(this);
    }
}
