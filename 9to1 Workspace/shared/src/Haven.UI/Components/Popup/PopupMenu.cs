namespace Haven.UI.Components;

public sealed record PopupMenuItem(
    string Label,
    Action Action,
    bool Destructive = false,
    string IconKey = "",
    bool Enabled = true);

/// <summary>
/// Haven-owned detached popup menu. The full-scene layer provides light-dismiss semantics while
/// the menu card is canvas-positioned beside its anchor, so opening it never participates in the
/// anchor row/message layout.
/// </summary>
public sealed class PopupMenu : Container
{
    private const double Edge = 8d;
    private const double AnchorGap = 6d;
    private const double Inset = 9, RowHeight = 42;
    public double Scale { get; }
    public double NaturalHeight(int rows) => (2 * Inset + Math.Max(1, rows) * RowHeight) * Scale;

    public PopupMenu(HavenElement anchor, HavenElement sceneRoot, IReadOnlyList<PopupMenuItem> items, double menuWidth = 220d, string accessibleName = "Actions menu", double scale = 1)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        ArgumentNullException.ThrowIfNull(sceneRoot);
        ArgumentNullException.ThrowIfNull(items);
        Anchor = anchor;
        Scale = double.IsFinite(scale) && scale > 0 ? scale : 1;
        menuWidth *= Scale;

        Layout = HavenLayout.Canvas;
        Name = "PopupMenuOverlay";
        SetValue(HavenProperties.Width, HavenLength.Percent(100));
        SetValue(HavenProperties.Height, HavenLength.Percent(100));
        SetValue(HavenProperties.LayoutParticipation, HavenLayoutParticipation.Overlay);
        SetValue(HavenProperties.ZIndex, 500);
        SetValue(HavenProperties.PointerEvents, HavenPointerEvents.ChildrenOnly);

        var dismiss = new Button { Variant = ButtonVariant.Text, Content = string.Empty, Name = "PopupDismiss" };
        dismiss.Accessibility.AccessibleName = "Dismiss menu";
        dismiss.Accessibility.Focusable = false;
        dismiss.SetValue(HavenProperties.Hover, false);
        dismiss.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        dismiss.SetValue(HavenProperties.Height, HavenLength.Percent(100));
        dismiss.SetValue(HavenProperties.MinHeight, HavenLength.Px(0));
        dismiss.SetValue(HavenProperties.Padding, HavenThickness.Zero);
        dismiss.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(0)));
        dismiss.SetValue(HavenProperties.Background, "Transparent");
        dismiss.SetValue(HavenProperties.ZIndex, 0);
        dismiss.Invoked += (_, _) => Dismiss();
        Add(dismiss);

        Card = new Container { Layout = HavenLayout.Vertical, Name = "PopupMenuCard" };
        Card.Accessibility.AccessibleName = accessibleName;
        Card.SetValue(HavenProperties.Width, HavenLength.Px(menuWidth));
        Card.SetValue(HavenProperties.MaxWidth, HavenLength.Percent(92));
        Card.SetValue(HavenProperties.Background, "SurfaceRaised");
        Card.SetValue(HavenProperties.BorderColor, "Border");
        Card.SetValue(HavenProperties.BorderWidth, HavenLength.Px(0));
        Card.SetValue(HavenProperties.Padding, HavenThickness.Uniform(HavenLength.Px(Inset * Scale)));
        Card.SetValue(HavenProperties.Gap, HavenLength.Px(0));
        Card.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(20 * Scale)));
        Card.SetValue(HavenProperties.Shadow, "Card");
        Card.SetValue(HavenProperties.ZIndex, 1);

        foreach (var item in items)
        {
            var menuItem = new Button
            {
                Content = item.Label,
                IconKey = item.IconKey,
                CommandScale = Scale,
                Variant = ButtonVariant.Navigation
            };
            menuItem.SetValue(HavenProperties.Width, HavenLength.Percent(100));
            menuItem.SetValue(HavenProperties.MinHeight, HavenLength.Px(RowHeight * Scale));
            var horizontal = HavenLength.Px(14 * Scale);
            var vertical = HavenLength.Px(8 * Scale);
            menuItem.SetValue(HavenProperties.Padding, new HavenThickness(horizontal, vertical, horizontal, vertical));
            menuItem.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(10 * Scale)));
            menuItem.SetValue(HavenProperties.FontSize, 14d * Scale);
            menuItem.SetValue(HavenProperties.FontWeight, 550);
            if (item.Destructive) menuItem.SetValue(HavenProperties.Foreground, "Danger");
            menuItem.SetValue(HavenProperties.Enabled, item.Enabled);
            menuItem.SetState(HavenElementState.Disabled, !item.Enabled);
            menuItem.Invoked += (_, _) =>
            {
                if (!item.Enabled) return;
                Dismiss();
                item.Action();
            };
            Card.Add(menuItem);
        }

        Add(Card);
        Position(anchor, sceneRoot, menuWidth, items.Count);
    }

    internal HavenElement Anchor { get; }
    public Container Card { get; }
    public event EventHandler? Dismissed;

    public void Dismiss()
    {
        var parent = Parent;
        if (parent is not null) parent.Remove(this);
        Dismissed?.Invoke(this, EventArgs.Empty);
    }

    private void Position(HavenElement anchor, HavenElement sceneRoot, double menuWidth, int itemCount)
    {
        var rootWidth = Math.Max(sceneRoot.Bounds.Width, menuWidth + Edge * 2);
        var rootHeight = Math.Max(sceneRoot.Bounds.Height, 120d);
        var anchorTop = anchor.Bounds.Y - sceneRoot.Bounds.Y;
        var anchorRight = anchor.Bounds.Right - sceneRoot.Bounds.X;
        var anchorBottom = anchor.Bounds.Bottom - sceneRoot.Bounds.Y;
        var estimatedHeight = NaturalHeight(itemCount);

        var left = Math.Clamp(anchorRight - menuWidth, Edge, Math.Max(Edge, rootWidth - menuWidth - Edge));
        var top = anchorBottom + AnchorGap;
        if (top + estimatedHeight > rootHeight - Edge)
            top = Math.Max(Edge, anchorTop - estimatedHeight - AnchorGap);

        Card.SetValue(HavenProperties.Left, HavenLength.Px(left));
        Card.SetValue(HavenProperties.Top, HavenLength.Px(top));
        Card.SetValue(HavenProperties.MaxHeight, HavenLength.Px(Math.Max(80d, rootHeight - top - Edge)));
        Card.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll);
    }
}
