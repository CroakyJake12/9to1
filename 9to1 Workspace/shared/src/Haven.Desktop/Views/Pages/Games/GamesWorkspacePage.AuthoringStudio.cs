using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Haven.SceneGraph;

namespace Haven.Desktop.Views.Pages.Games;

/// <summary>Shared visual pieces for the Games UE6 authoring surfaces (creation gallery,
/// template chooser and Component &amp; Feature Directory). Controls are built from the
/// shared CUI theme resources and update with Professional, Glow and custom themes.</summary>
internal sealed partial class GamesWorkspacePage
{
    private FontFamily StudioFont()
    {
        if (!this.TryFindResource("CuiFontFamilyInterface", out var value)) return FontFamily.Default;
        return value switch
        {
            FontFamily family => family,
            string name when !string.IsNullOrWhiteSpace(name) => new FontFamily(name),
            _ => FontFamily.Default
        };
    }

    private IBrush StudioBrush(string key, Color fallback)
    {
        if (this.TryFindResource(key, out var value) && value is IBrush brush) return brush;
        return new SolidColorBrush(fallback);
    }

    private void BindStudioBrush(AvaloniaObject target, AvaloniaProperty property, string key) =>
        target.Bind(property, this.GetResourceObservable(key));

    private TextBlock StudioText(string text, double size = 13, FontWeight? weight = null, string brush = "CuiTextBrush",
        bool wrap = true, Thickness? margin = null, double? maxWidth = null)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = size,
            FontFamily = StudioFont(),
            FontWeight = weight ?? FontWeight.Normal,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        BindStudioBrush(block, TextBlock.ForegroundProperty, brush);
        if (margin is { } padding) block.Margin = padding;
        if (maxWidth is { } width) block.MaxWidth = width;
        return block;
    }

    private Image? StudioIcon(string iconKey, double size)
    {
        var image = ResolveCatalogIcon(iconKey, this);
        return image is null ? null : new Image { Source = image, Width = size, Height = size, Stretch = Stretch.Uniform };
    }

    private Border StudioIconBadge(string iconKey, double size = 42, string? backgroundKey = null)
    {
        var badge = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size * 0.26),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Child = (Control?)StudioIcon(iconKey, size * 0.5) ?? StudioText("◆", size * 0.42, FontWeight.SemiBold, "CuiTextBrush", false)
        };
        BindStudioBrush(badge, Border.BackgroundProperty, backgroundKey ?? "CuiAccentSoftBrush");
        return badge;
    }

    private Border StudioSurface(Control child, Thickness? padding = null, double radius = 14, bool accent = false, bool subtle = false)
    {
        var border = new Border
        {
            Child = child,
            Padding = padding ?? new Thickness(16),
            CornerRadius = new CornerRadius(radius),
            ClipToBounds = true
        };
        BindStudioBrush(border, Border.BackgroundProperty, accent ? "CuiAccentSoftBrush" : subtle ? "CuiInputSurfaceBrush" : "CuiPanelBrush");
        BindStudioBrush(border, Border.BorderBrushProperty, accent ? "CuiAccentBrush" : "CuiLineBrush");
        border.BorderThickness = new Thickness(accent ? 1.5 : 1);
        return border;
    }

    private Border StudioButton(string content, bool primary, Action activate, string? iconKey = null, bool compact = false, bool enabled = true)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        if (iconKey is not null && StudioIcon(iconKey, compact ? 15 : 17) is { } icon)
            row.Children.Add(icon);
        row.Children.Add(StudioText(content, compact ? 12 : 13, FontWeight.SemiBold, primary ? "CuiAccentPrimaryForegroundBrush" : "CuiTextBrush", false));
        var button = new Border
        {
            Child = row,
            Padding = compact ? new Thickness(11, 6) : new Thickness(16, 9),
            MinHeight = compact ? 32 : 38,
            CornerRadius = new CornerRadius(10),
            Focusable = true,
            Cursor = new Cursor(StandardCursorType.Hand),
            Opacity = enabled ? 1 : 0.45,
            IsHitTestVisible = enabled
        };
        BindStudioBrush(button, Border.BackgroundProperty, primary ? "CuiAccentPrimaryBrush" : "CuiPanelBrush");
        BindStudioBrush(button, Border.BorderBrushProperty, primary ? "CuiAccentPrimaryBrush" : "CuiLineBrush");
        button.BorderThickness = new Thickness(1);
        AutomationProperties.SetName(button, content);
        void Default()
        {
            BindStudioBrush(button, Border.BackgroundProperty, primary ? "CuiAccentPrimaryBrush" : "CuiPanelBrush");
            BindStudioBrush(button, Border.BorderBrushProperty, primary ? "CuiAccentPrimaryBrush" : "CuiLineBrush");
            button.BorderThickness = new Thickness(1);
        }
        button.PointerEntered += (_, _) => BindStudioBrush(button, Border.BackgroundProperty, primary ? "CuiAccentPrimaryHoverBrush" : "CuiButtonHoverBrush");
        button.PointerExited += (_, _) => Default();
        button.PointerPressed += (_, e) => { BindStudioBrush(button, Border.BackgroundProperty, primary ? "CuiAccentPrimaryPressedBrush" : "CuiButtonPressedBrush"); e.Handled = true; };
        button.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            activate();
        };
        button.GotFocus += (_, _) => { BindStudioBrush(button, Border.BorderBrushProperty, "CuiFocusBrush"); button.BorderThickness = new Thickness(2); };
        button.LostFocus += (_, _) => Default();
        button.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Space)) return;
            e.Handled = true;
            activate();
        };
        return button;
    }

    private string _lastCardActivationName = "";
    private DateTime _lastCardActivationTime;

    private Border StudioCard(string title, string description, string iconKey, bool selected, Action activate,
        Action? doubleActivate = null, double width = 252, string? badge = null)
    {
        var stack = new StackPanel { Spacing = 8 };
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        top.Children.Add(StudioIconBadge(iconKey, 40));
        if (!string.IsNullOrWhiteSpace(badge))
        {
            var chip = new Border
            {
                Child = StudioText(badge!, 11.5, FontWeight.SemiBold, selected ? "CuiAccentPrimaryForegroundBrush" : "CuiTextSoftBrush", false),
                Padding = new Thickness(8, 3),
                CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top
            };
            BindStudioBrush(chip, Border.BackgroundProperty, selected ? "CuiAccentPrimaryBrush" : "CuiInputSurfaceBrush");
            Grid.SetColumn(chip, 1);
            top.Children.Add(chip);
        }
        stack.Children.Add(top);
        stack.Children.Add(StudioText(title, 15, FontWeight.SemiBold, "CuiTextBrush", true));
        stack.Children.Add(StudioText(description, 12, FontWeight.Normal, "CuiTextSoftBrush", true, maxWidth: width - 34));
        var card = new Border
        {
            Child = stack,
            Width = width,
            Padding = new Thickness(14),
            CornerRadius = new CornerRadius(14),
            Focusable = true,
            Cursor = new Cursor(StandardCursorType.Hand),
            ClipToBounds = true
        };
        AutomationProperties.SetName(card, title + ": " + description);
        ToolTip.SetTip(card, description);
        AdoptInteractiveCard(card, selected, activate, doubleActivate);
        return card;
    }

    private Border StudioTemplateTile(SceneGraphTemplateDefinition template, bool selected, Action activate, Action doubleActivate, double width = 214)
    {
        var stack = new StackPanel { Spacing = 9 };
        stack.Children.Add(new GamesTemplateIllustration
        {
            IllustrationKey = template.IllustrationKey ?? "template-blank",
            Height = 96,
            HorizontalAlignment = HorizontalAlignment.Stretch
        });
        stack.Children.Add(StudioText(template.Name, 14, FontWeight.SemiBold, "CuiTextBrush", true));
        stack.Children.Add(StudioText(template.Category + " · " + template.Components.Length + " components", 12, FontWeight.Medium, "CuiTextSoftBrush", false));
        var card = new Border
        {
            Child = stack,
            Width = width,
            Padding = new Thickness(10),
            CornerRadius = new CornerRadius(16),
            Focusable = true,
            Cursor = new Cursor(StandardCursorType.Hand),
            ClipToBounds = true
        };
        AutomationProperties.SetName(card, "Template " + template.Name + ": " + template.Description);
        ToolTip.SetTip(card, template.Description);
        AdoptInteractiveCard(card, selected, activate, doubleActivate);
        return card;
    }

    private void AdoptInteractiveCard(Border card, bool selected, Action activate, Action? doubleActivate = null)
    {
        void Default()
        {
            BindStudioBrush(card, Border.BackgroundProperty, selected ? "CuiAccentSoftBrush" : "CuiPanelBrush");
            BindStudioBrush(card, Border.BorderBrushProperty, selected ? "CuiAccentBrush" : "CuiLineBrush");
            card.BorderThickness = new Thickness(selected ? 2 : 1);
        }
        void Hover()
        {
            BindStudioBrush(card, Border.BackgroundProperty, selected ? "CuiAccentSoftBrush" : "CuiButtonHoverBrush");
            BindStudioBrush(card, Border.BorderBrushProperty, selected ? "CuiAccentBrush" : "CuiLineStrongBrush");
            card.BorderThickness = new Thickness(selected ? 2 : 1.5);
        }
        Default();
        card.PointerEntered += (_, _) => Hover();
        card.PointerExited += (_, _) => Default();
        card.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            BindStudioBrush(card, Border.BackgroundProperty, "CuiButtonPressedBrush");
            card.BorderThickness = new Thickness(2);
        };
        card.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            if (doubleActivate is not null)
            {
                var name = AutomationProperties.GetName(card) ?? card.GetHashCode().ToString();
                var now = DateTime.UtcNow;
                if (string.Equals(name, _lastCardActivationName, StringComparison.Ordinal)
                    && (now - _lastCardActivationTime).TotalMilliseconds <= 500)
                {
                    _lastCardActivationName = "";
                    doubleActivate();
                    return;
                }
                _lastCardActivationName = name;
                _lastCardActivationTime = now;
            }
            activate();
        };
        card.GotFocus += (_, _) => { BindStudioBrush(card, Border.BorderBrushProperty, "CuiFocusBrush"); card.BorderThickness = new Thickness(2); };
        card.LostFocus += (_, _) => Default();
        card.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Space)) return;
            e.Handled = true;
            activate();
        };
    }

    private TextBox StudioInput(string watermark, string value, Action<string> changed, double? width = null, bool multiline = false)
    {
        var box = new TextBox
        {
            Text = value,
            PlaceholderText = watermark,
            FontFamily = StudioFont(),
            FontSize = 13,
            MinHeight = 38,
            Padding = new Thickness(12, 8),
            VerticalContentAlignment = VerticalAlignment.Center,
            AcceptsReturn = multiline
        };
        if (width is { } fixedWidth) box.Width = fixedWidth;
        BindStudioBrush(box, TextBox.BackgroundProperty, "CuiInputSurfaceBrush");
        BindStudioBrush(box, TextBox.BorderBrushProperty, "CuiLineBrush");
        BindStudioBrush(box, TextBox.ForegroundProperty, "CuiTextBrush");
        AutomationProperties.SetName(box, watermark);
        box.TextChanged += (_, _) =>
        {
            if (box.Text != value) changed(box.Text ?? "");
            value = box.Text ?? "";
        };
        return box;
    }

    private ScrollViewer StudioScroll(Control content) => new()
    {
        Content = content,
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        Padding = new Thickness(0, 0, 8, 0)
    };

    private TextBlock StudioCategoryHeading(string text, string? eyebrow = null) =>
        StudioText(text, 19, FontWeight.Bold, "CuiTextBrush", true);

    private static string TemplateCapabilitySummary(SceneGraphTemplateDefinition template) =>
        template.RequiredFeatures.Length == 0 ? "Uses core project capabilities." : "Requires " + template.RequiredFeatures.Length + " capability bundle(s).";
}
