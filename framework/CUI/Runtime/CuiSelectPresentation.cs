using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;

namespace CakeOS.Cui.Runtime;

/// <summary>One menu surface for native selectors and command lists. The
/// visible panel owns its dimensions. The host reserves extra space for
/// the shadow instead of subtracting it from the rows and labels.</summary>
internal static class CuiSelectPresentation
{
    internal static void SizeMenu(Control trigger, Border frame)
    {
        void MeasureWindow()
        {
            var scale = CuiInterfaceScale.For(trigger);
            var viewport = TopLevel.GetTopLevel(trigger)?.ClientSize ?? default;
            var freeWidth = viewport.Width > 0 ? Math.Max(0, viewport.Width - frame.Margin.Left - frame.Margin.Right - 24) : double.PositiveInfinity;
            var freeHeight = viewport.Height > 0 ? Math.Max(0, viewport.Height - frame.Margin.Top - frame.Margin.Bottom - 24) : double.PositiveInfinity;
            // Multi-column symbol galleries choose their own intrinsic width.
            var gallery = trigger is CuiMenuItem { MenuColumns: > 1 };
            var touchMenu = OperatingSystem.IsAndroid() || OperatingSystem.IsIOS();
            var minimum = gallery ? 0 : (touchMenu ? 244 : 144) * scale;
            if (trigger is ComboBox field)
            {
                minimum = Math.Max(minimum, field.Bounds.Width);
                frame.MaxWidth = Math.Min(freeWidth, Math.Max(minimum, 460 * scale));
                frame.MaxHeight = Math.Min(freeHeight, field.IsSet(ComboBox.MaxDropDownHeightProperty)
                    ? field.MaxDropDownHeight : (touchMenu ? 418 : 308) * scale);
            }
            else
            {
                frame.MaxWidth = freeWidth;
                frame.MaxHeight = freeHeight;
            }
            frame.MinWidth = Math.Min(minimum, freeWidth);
        }
        void Changed(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property == Visual.BoundsProperty || args.Property == ComboBox.MaxDropDownHeightProperty ||
                args.Property == Layoutable.MarginProperty) MeasureWindow();
        }
        void Resources(object? sender, ResourcesChangedEventArgs args) => MeasureWindow();

        frame.AttachedToVisualTree += (_, _) =>
        {
            trigger.PropertyChanged += Changed;
            trigger.ResourcesChanged += Resources;
            MeasureWindow();
        };
        frame.DetachedFromVisualTree += (_, _) =>
        {
            trigger.PropertyChanged -= Changed;
            trigger.ResourcesChanged -= Resources;
        };
        MeasureWindow();
    }
}

public sealed partial class CuiControlLoader
{
    /// <summary>Add a column of registered host icons to the open list.
    /// The closed field stays one line. The same owner still supplies item
    /// identity, display text, keyboard search and selection.</summary>
    public void BindChoiceIcons(ComboBox owner, Func<object?, string?> selectIcon)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(selectIcon);
        if (owner.ItemTemplate is not null || owner.SelectionBoxItemTemplate is not null || owner.DisplayMemberBinding is not null)
            throw new InvalidOperationException("This selector already defines its presentation.");
        static TextBlock Label(object? value) => new()
        {
            Text = value?.ToString() ?? string.Empty,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1, IsHitTestVisible = false
        };
        owner.SelectionBoxItemTemplate = new FuncDataTemplate<object?>((value, _) => Label(value));
        owner.ItemTemplate = new FuncDataTemplate<object?>((value, _) =>
        {
            var scale = CuiInterfaceScale.For(owner);
            var row = new Grid
            {
                ColumnDefinitions = new("Auto,*"), ColumnSpacing = 12 * scale,
                IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center
            };
            var mark = new Image { Width = 18 * scale, Height = 18 * scale, VerticalAlignment = VerticalAlignment.Center };
            if (selectIcon(value) is { Length: > 0 } source && owner.TryFindResource("CuiTextBrush", out var ink) && ink is IBrush)
            {
                mark.Resources["CuiTextBrush"] = ink;
                mark.Source = _controlRegistry.ResolveImageSource(source, mark);
            }
            var label = Label(value);
            Grid.SetColumn(label, 1);
            row.Children.Add(mark);
            row.Children.Add(label);
            return row;
        });
    }
}
