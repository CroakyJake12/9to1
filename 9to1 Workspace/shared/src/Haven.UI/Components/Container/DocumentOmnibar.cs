namespace Haven.UI.Components;

/// <summary>Presentation primitives for document editors. Each app keeps its
/// own commands, selection, permissions, history and save receipts.</summary>
public static class DocumentOmnibar
{
    public static void ConfigureCommand(Button button, string icon, string name,
        string label = "", ButtonVariant variant = ButtonVariant.Ghost)
    {
        button.Variant = variant;
        button.IconKey = icon;
        button.Content = label;
        button.Accessibility.AccessibleName = name;
        button.Accessibility.Description = name;
        button.SetValue(HavenProperties.Height, HavenLength.Px(34));
        button.SetValue(HavenProperties.MinHeight, HavenLength.Px(34));
        button.SetValue(HavenProperties.MaxHeight, HavenLength.Px(34));
        button.SetValue(HavenProperties.FontSize, 13d);
        button.SetValue(HavenProperties.FontWeight, 600);
        button.SetValue(HavenProperties.Padding, label == "" ? HavenThickness.Zero : HavenThickness.Parse("0px 10px"));
        button.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(17)));
        button.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        if (label == "") button.SetValue(HavenProperties.Width, HavenLength.Px(34));
        else button.ClearValue(HavenProperties.Width, HavenValueSource.Explicit);
    }

    public static void ConfigureChoice(Select choice, double width)
    {
        choice.SetValue(HavenProperties.MinWidth, HavenLength.Px(width));
        choice.SetValue(HavenProperties.Width, HavenLength.Px(width));
        choice.SetValue(HavenProperties.MaxWidth, HavenLength.Px(width));
        choice.SetValue(HavenProperties.Height, HavenLength.Px(34));
        choice.SetValue(HavenProperties.MinHeight, HavenLength.Px(34));
        choice.SetValue(HavenProperties.MaxHeight, HavenLength.Px(34));
        choice.SetValue(HavenProperties.FontSize, 13d);
        choice.SetValue(HavenProperties.FontWeight, 600);
        choice.SetValue(HavenProperties.Background, "Transparent");
        choice.SetValue(HavenProperties.BorderWidth, HavenLength.Px(0));
        choice.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px 7px"));
        choice.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(16)));
        choice.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
    }

    public static void ConfigureTitle(Input title)
    {
        title.HoverFill = "SurfaceSecondary";
        title.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(14)));
        title.SetValue(HavenProperties.Column, 1);
        title.SetValue(HavenProperties.MinWidth, HavenLength.Px(0));
        title.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px 6px"));
        title.SetValue(HavenProperties.Height, HavenLength.Px(34));
        title.SetValue(HavenProperties.MinHeight, HavenLength.Px(34));
        title.SetValue(HavenProperties.MaxHeight, HavenLength.Px(34));
        title.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        title.SetValue(HavenProperties.FontSize, 13d);
        title.SetValue(HavenProperties.FontWeight, 650);
        title.SetValue(HavenProperties.Background, "Transparent");
        title.SetValue(HavenProperties.BorderWidth, HavenLength.Px(0));
    }

    public static void Compose(Container parent, Container document, Container editing, Container actions)
    {
        parent.Layout = HavenLayout.Grid;
        parent.Rows = "Auto";
        parent.SetValue(HavenProperties.Responsive, true);
        var index = 0;
        foreach (var group in new[] { document, editing, actions })
        {
            group.SetValue(HavenProperties.Column, index++);
            group.SetValue(HavenProperties.Row, 0);
            group.SetValue(HavenProperties.Height, HavenLength.Px(46));
            group.SetValue(HavenProperties.MinHeight, HavenLength.Px(46));
            group.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
            group.SetValue(HavenProperties.Padding, HavenThickness.Parse("6px"));
            group.SetValue(HavenProperties.Gap, HavenLength.Px(2));
            group.SetValue(HavenProperties.Background, "SurfaceRaised");
            group.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(23)));
            group.SetValue(HavenProperties.Overflow, HavenOverflow.Clip);
            parent.Add(group);
        }
    }

    /// <summary>Bound each group independently. The centre has a known
    /// command budget so no secondary action can displace the Save button.</summary>
    public static double Arrange(Container parent, Container document, Container editing, Container actions,
        double width, int titleWidth, int actionWidth)
    {
        var narrow = width < 760;
        var middle = Math.Max(0, width - titleWidth - actionWidth - (narrow ? 20 : 48));
        parent.Columns = $"{titleWidth}px 1fr {actionWidth}px";
        document.SetValue(HavenProperties.Width, HavenLength.Px(titleWidth));
        editing.SetValue(HavenProperties.Width, HavenLength.Px(middle));
        actions.SetValue(HavenProperties.Width, HavenLength.Px(actionWidth));
        parent.SetValue(HavenProperties.Padding, HavenThickness.Parse(narrow ? "6px 5px" : "8px 14px 10px 14px"));
        parent.SetValue(HavenProperties.Gap, HavenLength.Px(narrow ? 5 : 10));
        return middle;
    }

    public static (Container Host, Container Dot) CreateSaveIndicator(string name)
    {
        var holder = new Container
        {
            Name = name, Layout = HavenLayout.Grid, Columns = "1fr", Rows = "1fr"
        };
        holder.SetValue(HavenProperties.Width, HavenLength.Px(34));
        holder.SetValue(HavenProperties.Height, HavenLength.Px(34));
        holder.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        holder.SetValue(HavenProperties.Background, "Transparent");
        var dot = new Container { Name = name + ".Dot", Layout = HavenLayout.Grid };
        dot.SetValue(HavenProperties.Width, HavenLength.Px(5));
        dot.SetValue(HavenProperties.Height, HavenLength.Px(5));
        dot.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(2.5)));
        dot.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Center);
        dot.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.End);
        dot.SetValue(HavenProperties.PointerEvents, HavenPointerEvents.None);
        return (holder, dot);
    }

    public static void SetSaveState(Button command, Container dot, string name, string detail, string colour, bool visible = true)
    {
        command.Accessibility.AccessibleName = name;
        command.Accessibility.Description = string.IsNullOrWhiteSpace(detail) ? "Save (Ctrl+S)" : $"Save (Ctrl+S)\n{detail}";
        dot.SetValue(HavenProperties.Background, colour);
        dot.SetValue(HavenProperties.Visibility, visible ? HavenVisibility.Visible : HavenVisibility.Collapsed);
    }
}
