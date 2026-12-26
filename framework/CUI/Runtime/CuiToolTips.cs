using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace CakeOS.Cui.Runtime;

/// <summary>Presentation for authored hints. Input, delay and accessibility
/// still belong to the native tooltip and keyboard services.</summary>
public static class CuiToolTips
{
    public const int DelayMilliseconds = 620;
    private static readonly ConditionalWeakTable<Control, WeakReference<Control>> AdjacentRows = new();

    // A second toolbar row should not be obscured while reading a tab title.
    public static void KeepClear(Control row, Control otherRow)
    {
        AdjacentRows.GetValue(row, _ => new(otherRow)).SetTarget(otherRow);
    }

    internal static void Set(Control control, string? hint)
    {
        if (string.IsNullOrWhiteSpace(hint))
        {
            if (ToolTip.GetIsOpen(control)) ToolTip.SetIsOpen(control, false);
            ToolTip.SetTip(control, null);
            return;
        }
        if (ToolTip.GetConfigurePopup(control) is null)
        {
            ToolTip.SetConfigurePopup(control, CuiPopupPresentation.RequestNonInteractive);
            ToolTip.SetShowDelay(control, DelayMilliseconds);
            ToolTip.SetBetweenShowDelay(control, 0);
            if (ToolTip.GetPlacement(control) == PlacementMode.Pointer)
            {
                ToolTip.SetCustomPopupPlacementCallback(control, Place);
                ToolTip.SetPlacement(control, PlacementMode.Custom);
            }
            ToolTip.AddToolTipOpeningHandler(control, Opening);
            control.AddHandler(InputElement.PointerPressedEvent, Dismiss, RoutingStrategies.Tunnel, handledEventsToo: true);
        }
        ToolTip.SetTip(control, hint);
    }

    private static void Dismiss(object? sender, PointerPressedEventArgs args)
    {
        if (sender is Control control && ToolTip.GetIsOpen(control)) ToolTip.SetIsOpen(control, false);
    }

    private static void Opening(object? sender, CancelRoutedEventArgs args)
    {
        if (sender is not Control control || ToolTip.GetTip(control) is not string text) return;
        // A delayed pointer request can outlive its row during a navigation
        // or while a command temporarily disables its owner.
        if (!control.IsAttachedToVisualTree() || !control.IsEffectivelyVisible ||
            !control.IsPointerOver && !control.IsKeyboardFocusWithin)
        {
            args.Cancel = true;
            return;
        }
        // Keep shortcut hints and descriptions, and never drop the complete
        // title when an ellipsis has actually been painted.
        if (control is Button)
        {
            foreach (var label in control.GetVisualDescendants().OfType<TextBlock>())
            {
                if (!label.IsEffectivelyVisible || label.Bounds.Width <= 0 || label.Text != text) continue;
                if (!label.TextLayout.TextLines.Any(line => line.HasCollapsed || line.HasOverflowed))
                    args.Cancel = true;
                break;
            }
        }
        if (!args.Cancel) WatchVisibility(control);
    }

    // Retained tabs and inspectors hide an ancestor without detaching the
    // authored button. Observe the active hint only, for the time it is open.
    private static void WatchVisibility(Control control)
    {
        var chain = control.GetSelfAndVisualAncestors().ToArray();
        control.DetachedFromVisualTree += Detached;
        foreach (var item in chain) item.PropertyChanged += Changed;

        void Detached(object? sender, VisualTreeAttachmentEventArgs args) => Close();

        void Changed(object? sender, AvaloniaPropertyChangedEventArgs change)
        {
            if (change.Property == ToolTip.IsOpenProperty && ReferenceEquals(control, sender) && change.NewValue is false)
                Unsubscribe();
            else if (change.Property == Visual.IsVisibleProperty && change.NewValue is false)
                Close();
        }

        void Unsubscribe()
        {
            control.DetachedFromVisualTree -= Detached;
            foreach (var item in chain) item.PropertyChanged -= Changed;
        }

        void Close()
        {
            Unsubscribe();
            if (ToolTip.GetIsOpen(control)) ToolTip.SetIsOpen(control, false);
        }
    }

    private static void Place(CustomPopupPlacement popup)
    {
        var anchor = popup.AnchorRectangle;
        if (TopLevel.GetTopLevel(popup.Target) is { } root)
        {
            foreach (var parent in popup.Target.GetVisualAncestors().OfType<Control>())
            {
                if (!AdjacentRows.TryGetValue(parent, out var weak) || !weak.TryGetTarget(out var other) ||
                    !other.IsEffectivelyVisible || other.TranslatePoint(default, root) is not { } origin) continue;
                var top = Math.Min(anchor.Y, origin.Y);
                var bottom = Math.Max(anchor.Bottom, origin.Y + other.Bounds.Height);
                anchor = new Rect(anchor.X, top, anchor.Width, bottom - top);
                break;
            }
        }
        PlaceAt(popup, anchor);
    }

    /// <summary>The rectangle is in the owning top level's coordinates.
    /// A retained canvas can anchor to an individual command within it.</summary>
    public static void PlaceAt(CustomPopupPlacement popup, Rect anchor)
    {
        popup.AnchorRectangle = anchor;
        popup.Anchor = PopupAnchor.Bottom;
        popup.Gravity = PopupGravity.Bottom;
        popup.Offset = default;
        popup.ConstraintAdjustment = PopupPositionerConstraintAdjustment.SlideX |
            PopupPositionerConstraintAdjustment.FlipY | PopupPositionerConstraintAdjustment.SlideY;
    }
}
