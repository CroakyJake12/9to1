using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Embedding;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.GestureRecognizers;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace CakeOS.Cui.Runtime;

/// <summary>
/// CUI-owned backend templates. The pinned backend supplies behavior, input and
/// accessibility; no donor theme, donor selectors or AXAML loader participates.
/// Named parts below are the mature backend's private behavior adapter contract.
/// </summary>
public static class CuiControlTemplates
{
    private static readonly Lazy<ResourceDictionary> Catalogue = new(CreateCatalogue);

    // NOTE: there is intentionally NO process-wide ToolTip.DefaultConfigurePopup registration here.
    // Per-open transparency routing for CUI tooltips is established through the narrow per-control
    // attached ConfigurePopup path (CuiControlLoader sets ToolTip.SetConfigurePopup on authored
    // controls), so unrelated non-CUI tooltip producers are never configured by this runtime.
    public static void Populate(IResourceDictionary resources)
    { foreach(var entry in Catalogue.Value) resources[entry.Key]=entry.Value; }
    public static bool TryGet(Type backendType,out IControlTemplate? template)
    {
        // Ordinary adapters may subclass a supported primitive for behavior.
        // Resolve its nearest CUI template explicitly; backend style lookup must
        // never choose an inherited donor template for that subclass.
        for (var type = backendType; type is not null; type = type.BaseType)
            if(Catalogue.Value.TryGetValue(type,out var value) && value is ControlTheme theme && theme.Setters.SingleOrDefault() is Setter setter && setter.Value is IControlTemplate found)
            { template=found;return true; }
        template=null;return false;
    }
    private static ResourceDictionary CreateCatalogue()
    {
        var resources=new ResourceDictionary();
        Add<Button>(resources, Button); Add<RepeatButton>(resources, Button); Add<ToggleButton>(resources, Button);
        Add<CheckBox>(resources, Choice); Add<RadioButton>(resources, Choice); Add<ToggleSwitch>(resources, Switch);
        Add<TextBox>(resources, TextInput); Add<ScrollViewer>(resources, Scroll); Add<ScrollBar>(resources, ScrollBar);
        Add<Thumb>(resources, (owner, _) => Frame(owner)); Add<Slider>(resources, Slider);
        Add<CuiResizeInput>(resources, (owner, _) =>
        {
            var handle = new Border { Width = 2, Height = 32, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            Resource(handle, Border.BackgroundProperty, "CuiLineBrush");
            return Frame(owner, handle);
        });
        Add<ComboBox>(resources, Select); Add<ComboBoxItem>(resources, Content); Add<ListBoxItem>(resources, Content);
        Add<ListBox>(resources, Items); Add<ItemsControl>(resources, Items); Add<TreeView>(resources, Items);
        Add<TreeViewItem>(resources, TreeItem); Add<Menu>(resources, Items);
        Add<ContextMenu>(resources, (owner, scope) => PopupFrame(owner, new ScrollViewer { Content = ItemPresenter(owner, scope) }));
        Add<MenuItem>(resources, MenuItem); Add<TabControl>(resources, Tabs); Add<TabItem>(resources, Header);
        Add<CuiMenuItem>(resources, (owner, scope) => MenuItem(owner, scope));
        Add<ContentControl>(resources, Content); Add<UserControl>(resources, Content);
        // An overlay popup paints above the window's adorner layer. Its keyboard
        // focus indicator belongs above the popup's own content, as on a native root.
        Add<OverlayPopupHost>(resources, (owner, scope) => Frame(owner, ContentLayers(owner, scope)));
        Add<ToolTip>(resources, ToolTipFrame);
        Add<NumericUpDown>(resources, Numeric); Add<ButtonSpinner>(resources, Spinner);
        Add<ProgressBar>(resources, Progress); Add<Separator>(resources, Separator);
        Add<DataValidationErrors>(resources, Content); Add<Expander>(resources, Expander);
        Add<Window>(resources, TopLevelContent);
        Add<EmbeddableControlRoot>(resources, TopLevelContent);
        Add<PopupRoot>(resources, TopLevelContent);
        return resources;
    }

    private static void Add<T>(IResourceDictionary resources, Func<T, INameScope, Control> build) where T : TemplatedControl
    {
        var theme = new ControlTheme(typeof(T));
        theme.Setters.Add(new Setter(TemplatedControl.TemplateProperty, new FuncControlTemplate<T>((owner, names) =>
        {
            CuiPropertyPresentation.Attach(owner);
            return build(owner, names);
        })));
        resources[typeof(T)] = theme;
    }

    private static T Name<T>(T control, string name, INameScope scope) where T : Control
    { control.Name = name; scope.Register(name, control); return control; }
    private static void Bind(AvaloniaObject target, AvaloniaProperty property, object source, string path, bool twoWay = false) =>
        target.Bind(property, new Binding(path) { Source = source, Mode = twoWay ? BindingMode.TwoWay : BindingMode.OneWay });
    private static void Resource(Control target, AvaloniaProperty property, string key) =>
        target.Bind(property, target.GetResourceObservable(key));
    private static CuiMaterialBorder Frame(TemplatedControl owner, Control? content = null)
    {
        var frame = new CuiMaterialBorder { Child = content };
        Bind(frame, Border.BackgroundProperty, owner, "Background"); Bind(frame, Border.BorderBrushProperty, owner, "BorderBrush");
        Bind(frame, Border.BorderThicknessProperty, owner, "BorderThickness"); Bind(frame, Border.CornerRadiusProperty, owner, "CornerRadius");
        if (owner is Avalonia.Controls.Button or TextBox or ComboBox or ListBoxItem or RangeBase or Avalonia.Controls.MenuItem or Thumb or NumericUpDown)
            _ = new CuiHoverFeedback(owner, frame);
        return frame;
    }
    private static ContentPresenter Presenter(TemplatedControl owner, INameScope scope, string name = "PART_ContentPresenter", string property = "Content")
    {
        var presenter = Name(owner is Avalonia.Controls.Button or ListBoxItem or Avalonia.Controls.MenuItem or TabItem
            ? new CommandPresenter() : new ContentPresenter(), name, scope);
        // A retiring template must release its visual content when its templated
        // parent is removed. A Binding with Source=owner survives that removal
        // and leaves the same Control parented by the old presenter on retemplate.
        var content = AvaloniaPropertyRegistry.Instance.FindRegistered(owner, property)
            ?? throw new InvalidOperationException($"No canonical template content property '{property}'.");
        var contentTemplate = AvaloniaPropertyRegistry.Instance.FindRegistered(owner, property == "Header" ? "HeaderTemplate" : "ContentTemplate")
            ?? throw new InvalidOperationException("No canonical content-template property.");
        presenter.Bind(ContentPresenter.ContentProperty, new TemplateBinding(content));
        presenter.Bind(ContentPresenter.ContentTemplateProperty, new TemplateBinding(contentTemplate));
        Bind(presenter, ContentPresenter.PaddingProperty, owner, "Padding");
        if (owner is ListBoxItem or TabItem) AlignDropdownContent(owner, presenter);
        else
        {
            Bind(presenter, ContentPresenter.HorizontalContentAlignmentProperty, owner, "HorizontalContentAlignment");
            Bind(presenter, ContentPresenter.VerticalContentAlignmentProperty, owner, "VerticalContentAlignment");
        }
        return presenter;
    }

    /// <summary>Respect an authored hit area even when its theme was designed
    /// for a larger button. Preserve the actual glyphs, reducing only the
    /// decorative inset if it would otherwise clip a single line or icon.</summary>
    private sealed class CommandPresenter : ContentPresenter
    {
        private Thickness _inset;

        protected override Size MeasureOverride(Size availableSize)
        {
            if (Child is not (TextBlock or Image)) return base.MeasureOverride(availableSize);
            var content = Child;
            var padding = Padding;
            // Asymmetric insets often reserve a leading icon or a trailing
            // disclosure. An ellipsised or wrapping label must respect them.
            // Only centred, single-item controls may reclaim both edges.
            var mayTrimX = padding.Left == padding.Right && HorizontalContentAlignment == HorizontalAlignment.Center &&
                (content is Image || Content is string && content is TextBlock { TextWrapping: TextWrapping.NoWrap });
            var mayTrimY = padding.Top == padding.Bottom;
            if (!mayTrimX && !mayTrimY || padding == default)
            {
                _inset = padding;
                return base.MeasureOverride(availableSize);
            }
            var measuredWidth = mayTrimX ? availableSize.Width : Math.Max(0, availableSize.Width - padding.Left - padding.Right);
            content.Measure(new Size(measuredWidth, availableSize.Height));
            static double Scale(double available, double wanted, double total) =>
                total <= 0 || !double.IsFinite(available) ? 1 : Math.Clamp((available - wanted) / total, 0, 1);
            var x = mayTrimX ? Scale(availableSize.Width, content.DesiredSize.Width, padding.Left + padding.Right) : 1;
            var y = mayTrimY ? Scale(availableSize.Height, content.DesiredSize.Height, padding.Top + padding.Bottom) : 1;
            _inset = new Thickness(padding.Left * x, padding.Top * y, padding.Right * x, padding.Bottom * y);
            if (_inset == padding) return base.MeasureOverride(availableSize);
            return new Size(content.DesiredSize.Width + _inset.Left + _inset.Right,
                content.DesiredSize.Height + _inset.Top + _inset.Bottom);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (Child is not (TextBlock or Image)) return base.ArrangeOverride(finalSize);
            // A presenter's desired height can include its own margin. Align
            // the measured label in the actual inner control rectangle.
            var area = new Rect(finalSize).Deflate(_inset);
            var width = HorizontalContentAlignment == HorizontalAlignment.Stretch ? area.Width : Math.Min(area.Width, Child.DesiredSize.Width);
            var height = VerticalContentAlignment == VerticalAlignment.Stretch ? area.Height : Math.Min(area.Height, Child.DesiredSize.Height);
            var left = HorizontalContentAlignment switch
            {
                HorizontalAlignment.Center => area.X + (area.Width - width) / 2,
                HorizontalAlignment.Right => area.Right - width,
                _ => area.Left
            };
            var top = VerticalContentAlignment switch
            {
                VerticalAlignment.Center => area.Y + (area.Height - height) / 2,
                VerticalAlignment.Bottom => area.Bottom - height,
                _ => area.Top
            };
            Child.Arrange(new Rect(left, top, width, height));
            return finalSize;
        }
    }

    private static Control Button(Button owner, INameScope scope)
    {
        var frame = Frame(owner, Presenter(owner, scope));
        _ = new CuiButtonFeedback(owner, frame);
        CuiPropertyPresentation.BindCommandFocusFrame(owner, frame);
        return frame;
    }
    private static Control Content(ContentControl owner, INameScope scope)
    {
        if (owner is ComboBoxItem option)
        {
            CuiPropertyPresentation.ConfigurePart(owner, CuiPropertyPresentation.TemplatePart.FloatingMenuItem);
            var label = Presenter(owner, scope);
            label.Padding = default;
            label.MaxLines = 1;
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            label.FontWeight = FontWeight.SemiBold;
            var row = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12 };
            Bind(row, Control.MarginProperty, owner, "Padding");
            var check = SelectionMark();
            check.Opacity = option.IsSelected ? 1 : 0;
            option.PropertyChanged += (_, change) =>
            {
                if (change.Property == ListBoxItem.IsSelectedProperty) check.Opacity = option.IsSelected ? 1 : 0;
            };
            Grid.SetColumn(check, 1);
            row.Children.Add(label);
            row.Children.Add(check);
            return Frame(owner, row);
        }
        return Frame(owner, Presenter(owner, scope));
    }
    private static Control Header(HeaderedContentControl owner, INameScope scope) => Frame(owner, Presenter(owner, scope, property: "Header"));

    private static VisualLayerManager ContentLayers(TemplatedControl owner, INameScope scope) =>
        Name(new VisualLayerManager { Child = Presenter(owner, scope) }, "PART_VisualLayerManager", scope);

    private static Control TopLevelContent(TopLevel owner, INameScope scope)
    {
        // Popups, menu light-dismiss and text selection require the native root
        // layers even when all visible chrome comes from CUI-owned templates.
        var layers = ContentLayers(owner, scope);
        var fallback = Name(new Border { IsHitTestVisible = false }, "PART_TransparencyFallback", scope);
        // Popup roots host floating popup chrome whose rounded surface and shadow margin must remain
        // transparent. The donor PopupRoot default Background is white, so an unmodified root would
        // paint one opaque white rectangle behind every popup (the observed defect). CUI owns the
        // popup backdrop: leave the root backing transparent and give TopLevel's transparency
        // fallback a distinct guaranteed-Opaque semantic brush. The popup chrome (CuiMaterialBorder)
        // keeps using CuiPopupSurfaceBrush, so material/transparency of the visible surface is
        // preserved independently. The fallback border is driven by an alpha-aware, lifetime-owned
        // projection (CuiTransparencyFallback): when real per-pixel alpha was negotiated it stays
        // unpainted across theme changes; only a positively opaque destination paints the latest
        // opaque semantic color. Normal full-window roots keep the shared Frame (owner-bound
        // background).
        if (owner is PopupRoot popupRoot)
        {
            // The donor PopupRoot default Background is white; leave the root backing transparent so only
            // the themed chrome (rounded surface + shadow margin) paints. The alpha-aware fallback border
            // paints the guaranteed-Opaque semantic brush only on a positively opaque destination.
            owner.Background = Brushes.Transparent;
            owner.Bind(TopLevel.TransparencyBackgroundFallbackProperty, owner.GetResourceObservable("CuiPopupOpaqueFallbackBrush"));
            CuiTransparencyFallback.Attach(popupRoot, fallback);
            return new Panel { Children = { fallback, new CuiMaterialBorder { Child = layers } } };
        }
        return new Panel { Children = { fallback, Frame(owner, layers) } };
    }

    private static Control Choice(ToggleButton owner, INameScope scope)
    {
        var row = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 8 };
        var tick = new Avalonia.Controls.Shapes.Path
        {
            Name = "CuiChoiceTick", Data = Geometry.Parse("M2,7 L5.5,10.5 L12,2.5"),
            Width = 14, Height = 14, Stretch = Stretch.Uniform,
            StrokeThickness = 2.6, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        var dash = new Avalonia.Controls.Shapes.Path
        {
            Name = "CuiChoiceIndeterminate", Data = Geometry.Parse("M2,7 L12,7"),
            Width = 12, Height = 3, Stretch = Stretch.Uniform,
            StrokeThickness = 2.6, StrokeLineCap = PenLineCap.Round,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        var dot = new Avalonia.Controls.Shapes.Ellipse
        {
            Name = "CuiChoiceRadioDot", Width = 10, Height = 10,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        var box = new Border { Name = "CuiChoiceBox", Child = new Panel { Children = { tick, dash, dot } }, VerticalAlignment = VerticalAlignment.Center };
        Resource(box, Control.WidthProperty, "CuiChoiceSize"); Resource(box, Control.HeightProperty, "CuiChoiceSize");
        Resource(box, Border.CornerRadiusProperty, owner is RadioButton ? "CuiThumbRadius" : "CuiChoiceRadius");
        object? Token(string key) => owner.TryFindResource(key, out var value) ? value : null;
        void Update()
        {
            var active = owner.IsChecked != false;
            var high = Token("CuiHighContrast") is true;
            box.Background = active ? Token("CuiAccentPrimaryBrush") as IBrush ?? owner.Background : owner.Background;
            box.BorderBrush = active && !high ? Brushes.Transparent : owner.BorderBrush;
            box.BorderThickness = owner.BorderThickness;
            var ink = active ? Token("CuiAccentPrimaryForegroundBrush") as IBrush ?? owner.Foreground : owner.Foreground;
            tick.Stroke = ink; dash.Stroke = ink; dot.Fill = ink;
            tick.IsVisible = owner is not RadioButton && owner.IsChecked == true;
            dot.IsVisible = owner is RadioButton && owner.IsChecked == true;
            dash.IsVisible = owner.IsChecked is null;
        }
        var subscriptions = new List<IDisposable>();
        void Changed(object? sender, AvaloniaPropertyChangedEventArgs change)
        {
            if (change.Property.Name is "IsChecked" or "Background" or "Foreground" or "BorderBrush" or "BorderThickness") Update();
        }
        row.AttachedToVisualTree += (_, _) =>
        {
            if (subscriptions.Count != 0) return;
            owner.PropertyChanged += Changed;
            foreach (var key in new[] { "CuiAccentPrimaryBrush", "CuiAccentPrimaryForegroundBrush", "CuiHighContrast" })
                subscriptions.Add(owner.GetResourceObservable(key).Subscribe(new TemplateValueObserver(_ => Update())));
            Update();
        };
        row.DetachedFromVisualTree += (_, _) =>
        {
            owner.PropertyChanged -= Changed;
            foreach (var subscription in subscriptions) subscription.Dispose();
            subscriptions.Clear();
        };
        var presenter = Presenter(owner, scope); Grid.SetColumn(presenter, 1);
        row.Children.Add(box); row.Children.Add(presenter);
        Update();
        return row;
    }

    /// <summary>
    /// CUI-owned real toggle switch (track + sliding thumb). This is a distinct primitive from the
    /// checkbox Choice template: it paints a themed rail whose fill flips to the accent when the
    /// switch is on, and positions a round thumb on the checked side.
    ///
    /// The pinned ToggleSwitch backend owns the toggle/pointer/keyboard behavior, so this template
    /// must provide the backend's named geometry contract rather than a parallel hand-rolled mover:
    ///   * PART_SwitchKnob (Panel) — the coordinate space/range the moving knob travels inside. The
    ///     backend reads its Bounds.Width to decide the on-position and drag midpoint.
    ///   * PART_MovingKnobs (Panel) — the panel the backend moves via Canvas.Left (0 off, switchKnob
    ///     width on); it carries the actual round thumb visual, so the visible thumb really moves.
    /// Pointer press/release/move handlers, drag, keyboard Space/Enter activation and the
    /// IToggleProvider automation peer are all native backend behavior. The typed projection still
    /// supplies disabled/hover/focus/validation state paint via the shared CUI state model.
    /// </summary>
    private static Control Switch(ToggleSwitch owner, INameScope scope)
    {
        var offTrack = new Border();
        Resource(offTrack, Border.BackgroundProperty, "CuiSwitchTrackBrush");
        Resource(offTrack, Border.CornerRadiusProperty, "CuiSwitchTrackRadius");
        var hoverTrack = new Border();
        Resource(hoverTrack, Border.BackgroundProperty, "CuiSwitchHoverBrush");
        Resource(hoverTrack, Border.CornerRadiusProperty, "CuiSwitchTrackRadius");
        var onTrack = new Border();
        Resource(onTrack, Border.BackgroundProperty, "CuiAccentPrimaryBrush");
        Resource(onTrack, Border.CornerRadiusProperty, "CuiSwitchTrackRadius");

        var surface = new Panel { Children = { offTrack, hoverTrack, onTrack } };
        var track = Name(new Border
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            ClipToBounds = true,
            Child = surface
        }, "PART_Track", scope);
        Resource(track, Control.WidthProperty, "CuiSwitchWidth");
        Resource(track, Control.HeightProperty, "CuiSwitchHeight");

        double Resolve(string key, double fallback) =>
            owner.TryFindResource(key, out var value) && value is double resolved ? resolved : fallback;

        var width = Resolve("CuiSwitchWidth", 40);
        var thumbSize = Resolve("CuiSwitchThumbSize", 18);
        var hPad = Resolve("CuiSwitchPad", 3);
        var vPad = Resolve("CuiSwitchVPad", 2);
        // Travel range of the moving knob = rail width minus the two horizontal pads and the thumb,
        // so the thumb never overflows the rail (off at hPad, on at width - hPad - thumbSize).
        var travel = Math.Max(0, width - (2 * hPad) - thumbSize);

        var switchKnob = Name(new Canvas
        {
            Width = travel,
            Height = thumbSize,
            Margin = new Thickness(hPad, vPad, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        }, "PART_SwitchKnob", scope);

        var thumb = Name(new Border
        {
            Width = thumbSize,
            Height = thumbSize,
            IsHitTestVisible = false
        }, "PART_Thumb", scope);
        Resource(thumb, Border.BackgroundProperty, "CuiSwitchThumbBrush");
        Resource(thumb, Border.CornerRadiusProperty, "CuiSwitchThumbRadius");

        var movingKnobs = Name(new Panel
        {
            Width = thumbSize,
            Height = thumbSize,
            Children = { thumb }
        }, "PART_MovingKnobs", scope);
        switchKnob.Children.Add(movingKnobs);
        surface.Children.Add(switchKnob);

        void Update()
        {
            var on = owner.IsChecked == true;
            onTrack.IsVisible = on;
            hoverTrack.IsVisible = !on && owner.IsPointerOver && owner.IsEffectivelyEnabled;
        }
        owner.PropertyChanged += (_, change) =>
        {
            if (change.Property == ToggleButton.IsCheckedProperty
                || change.Property.Name is "IsPointerOver" or "IsEnabled" or "IsEffectivelyEnabled")
                Update();
        };
        track.SizeChanged += (_, _) => Update();
        if (string.IsNullOrEmpty(AutomationProperties.GetName(owner)))
            AutomationProperties.SetName(owner, "Toggle switch");
        Update();
        return track;
    }

    /// <summary>Prepare a detached document input for printing. Keep the shaped
    /// glyphs, paper, border and padding without a window-dependent scroll host,
    /// selection, composing text, placeholder, caret or validation UI.</summary>
    public static void PrepareDocumentText(TextBox input)
    {
        if (TopLevel.GetTopLevel(input) is not null || input.PasswordChar != default)
            throw new InvalidOperationException("Only detached document fields can be printed.");
        CuiPropertyPresentation.Set(input, "Template", DocumentTextTemplate, CuiPropertyLevel.Instance, "Document rendering");
    }

    private static readonly IControlTemplate DocumentTextTemplate =
        new FuncControlTemplate<TextBox>((owner, scope) =>
        {
            if (owner.PasswordChar != default) throw new InvalidOperationException("Cannot print a protected field.");
            var text = Name(new CuiFormattedTextPresenter
            {
                Text = owner.Text, Presentation = CuiFormattedTextInput.GetPresentation(owner),
                TextAlignment = owner.TextAlignment, TextWrapping = owner.TextWrapping,
                FontFamily = owner.FontFamily, FontSize = owner.FontSize, FontWeight = owner.FontWeight,
                FontStyle = owner.FontStyle, Foreground = owner.Foreground, LineHeight = owner.LineHeight,
                FlowDirection = owner.FlowDirection, ShowSelectionHighlight = false,
                VerticalAlignment = owner.IsSet(TextBox.VerticalContentAlignmentProperty)
                    ? owner.VerticalContentAlignment : VerticalAlignment.Top
            }, "PART_TextPresenter", scope);
            return Frame(owner, new Grid { ClipToBounds = true, Margin = owner.Padding, Children = { text } });
        });

    private static Control TextInput(TextBox owner, INameScope scope)
    {
        if(owner.ContextMenu is null)
        {
            var menu=new ContextMenu();
            // Route the text-input context menu popup through the shared per-open transparency request seam.
            menu.ConfigurePopup = CuiPopupOwnerLifetime.ConfigureMenu;
            foreach(var (label,path,action) in new (string,string?,Action)[] { ("Cut","CanCut",owner.Cut),("Copy","CanCopy",owner.Copy),("Paste","CanPaste",owner.Paste),("Select all",null,owner.SelectAll) })
            {
                var item=new CuiMenuItem { Header=label }; if(path is not null) Bind(item,Control.IsEnabledProperty,owner,path);
                item.Click+=(_,_)=>action();menu.Items.Add(item);
            }
            owner.ContextMenu=menu;owner.DetachedFromVisualTree+=(_,_)=>menu.Close();
        }
        var text = Name(new CuiFormattedTextPresenter(), "PART_TextPresenter", scope);
        text.Bind(CuiFormattedTextPresenter.PresentationProperty, owner.GetObservable(CuiFormattedTextInput.PresentationProperty));
        text.Bind(CuiFormattedTextPresenter.InlineProperty, owner.GetObservable(CuiFormattedTextInput.InlineProperty));
        foreach (var (property, path) in new (AvaloniaProperty, string)[]
        {
            (TextPresenter.CaretIndexProperty,"CaretIndex"),(TextPresenter.SelectionStartProperty,"SelectionStart"),
            (TextPresenter.SelectionEndProperty,"SelectionEnd"),(TextPresenter.SelectionBrushProperty,"SelectionBrush"),
            (TextPresenter.SelectionForegroundBrushProperty,"SelectionForegroundBrush"),(TextPresenter.CaretBrushProperty,"CaretBrush"),
            (TextPresenter.TextWrappingProperty,"TextWrapping"),(TextPresenter.TextAlignmentProperty,"TextAlignment"),
            (TextPresenter.LineHeightProperty,"LineHeight"),
            (TextPresenter.PasswordCharProperty,"PasswordChar"),(TextPresenter.RevealPasswordProperty,"RevealPassword"),
            (TextElement.FontFamilyProperty,"FontFamily"),(TextElement.FontSizeProperty,"FontSize"),
            (TextElement.FontWeightProperty,"FontWeight"),(TextElement.FontStyleProperty,"FontStyle"),
            (TextElement.ForegroundProperty,"Foreground")
        }) Bind(text, property, owner, path);
        Bind(text, TextPresenter.TextProperty, owner, "Text", true);
        var placeholder = new TextBlock { IsHitTestVisible = false };
        Bind(placeholder, TextBlock.TextProperty, owner, "PlaceholderText");
        Bind(placeholder, TextBlock.ForegroundProperty, owner, "PlaceholderForeground");
        Bind(placeholder, TextBlock.TextWrappingProperty, owner, "TextWrapping");
        void Placeholder() => placeholder.IsVisible = string.IsNullOrEmpty(owner.Text) && string.IsNullOrEmpty(text.PreeditText);
        owner.PropertyChanged += (_, change) => { if (change.Property == TextBox.TextProperty) Placeholder(); };
        text.PropertyChanged += (_, change) => { if (change.Property.Name == "PreeditText") Placeholder(); };
        Placeholder();
        // Use the same alignment for placeholder and text, including while
        // an input method is composing. An authored or styled value wins.
        // Auto follows the field's actual line behaviour, not a fixed character
        // threshold that could jerk a one-line field up and down while typing.
        var surface = new Grid { Children = { placeholder, text }, Cursor = new Cursor(StandardCursorType.Ibeam) };
        void AlignText()
        {
            var longField = owner.AcceptsReturn || owner.TextWrapping != TextWrapping.NoWrap
                || (owner.Text?.IndexOfAny(['\r', '\n']) ?? -1) >= 0;
            var alignment = owner.IsSet(TextBox.VerticalContentAlignmentProperty)
                ? owner.VerticalContentAlignment : longField ? VerticalAlignment.Top : VerticalAlignment.Center;
            text.VerticalAlignment = alignment;
            placeholder.VerticalAlignment = alignment;
        }
        owner.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBox.AcceptsReturnProperty || change.Property == TextBox.TextWrappingProperty
                || change.Property == TextBox.TextProperty || change.Property == TextBox.VerticalContentAlignmentProperty)
                AlignText();
        };
        Bind(placeholder, TextBlock.TextAlignmentProperty, owner, "TextAlignment");
        AlignText();
        var scroll = Name(new ScrollViewer { Content = surface, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, "PART_ScrollViewer", scope);
        scroll.Bind(ScrollViewer.HorizontalScrollBarVisibilityProperty, owner.GetObservable(ScrollViewer.HorizontalScrollBarVisibilityProperty));
        scroll.Bind(ScrollViewer.VerticalScrollBarVisibilityProperty, owner.GetObservable(ScrollViewer.VerticalScrollBarVisibilityProperty));
        var inner = new Grid { ColumnDefinitions = new("Auto,*,Auto,Auto"), Children = { scroll } }; Grid.SetColumn(scroll, 1);
        var left = new ContentPresenter(); Bind(left, ContentPresenter.ContentProperty, owner, "InnerLeftContent"); inner.Children.Add(left);
        var right = new ContentPresenter(); Bind(right, ContentPresenter.ContentProperty, owner, "InnerRightContent"); Grid.SetColumn(right,2); inner.Children.Add(right);
        var invalid = ValidationMarker(owner, scope); Grid.SetColumn(invalid, 3); inner.Children.Add(invalid);
        Bind(inner, Control.MarginProperty, owner, "Padding");
        return Frame(owner, inner);
    }

    private static Control ValidationMarker(Control owner, INameScope scope)
    {
        // A shape cue remains visible when high contrast intentionally shares
        // the same foreground for ordinary borders and invalid outlines.
        var marker = Name(new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M 8,1 L 15,15 L 1,15 Z M 8,5 L 8,9 M 8,11 L 8,12"),
            Width = 16, Height = 16, Margin = new Thickness(8, 0, 0, 0),
            StrokeThickness = 1.5, VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        }, "PART_ValidationIndicator", scope);
        Resource(marker, Avalonia.Controls.Shapes.Shape.StrokeProperty, "CuiValidationBrush");
        marker.Bind(Control.IsVisibleProperty, owner.GetObservable(CuiInputValidationProperties.HasErrorProperty));
        AutomationProperties.SetName(marker, "Invalid value");
        return marker;
    }

    private static Control Scroll(ScrollViewer owner, INameScope scope)
    {
        var root = new Grid { ColumnDefinitions = new("*,Auto"), RowDefinitions = new("*,Auto") };
        // Keep wheel input inside the presenter even when the pointer is over a gap between children.
        var content = Name(new ScrollContentPresenter { Background = Brushes.Transparent }, "PART_ContentPresenter", scope);
        Bind(content, ContentPresenter.PaddingProperty, owner, "Padding");
        var vertical = Name(new ScrollBar { Orientation = Orientation.Vertical }, "PART_VerticalScrollBar", scope);
        var horizontal = Name(new ScrollBar { Orientation = Orientation.Horizontal }, "PART_HorizontalScrollBar", scope);
        Grid.SetColumn(vertical, 1); Grid.SetRow(horizontal, 1);
        root.Children.Add(content); root.Children.Add(vertical); root.Children.Add(horizontal);
        var gesture = new ScrollGestureRecognizer();
        Bind(gesture, ScrollGestureRecognizer.CanHorizontallyScrollProperty, content, "CanHorizontallyScroll");
        Bind(gesture, ScrollGestureRecognizer.CanVerticallyScrollProperty, content, "CanVerticallyScroll");
        content.GestureRecognizers.Add(gesture);
        return root;
    }

    private static Control ScrollBar(ScrollBar owner, INameScope scope)
    {
        CuiPropertyPresentation.ConfigurePart(owner,CuiPropertyPresentation.TemplatePart.ScrollBar);
        var thumb = new Thumb();CuiPropertyPresentation.ConfigurePart(thumb,CuiPropertyPresentation.TemplatePart.ScrollThumb);
        CuiPropertyPresentation.Set(thumb, "Template", new FuncControlTemplate<Thumb>((target, _) => ScrollThumbFace(target, owner)),
            CuiPropertyLevel.Theme, "CUI scrollbar face", 1);
        var track = Name(new Track { Thumb = thumb },"PART_Track",scope);
        Bind(track, Track.MinimumProperty, owner, "Minimum"); Bind(track, Track.MaximumProperty, owner, "Maximum");
        Bind(track, Track.ViewportSizeProperty, owner, "ViewportSize"); Bind(track, Track.ValueProperty, owner, "Value", true);
        Bind(track, Track.OrientationProperty, owner, "Orientation");
        track.Bind(Track.IsDirectionReversedProperty,new Binding("Orientation")
        { Source=owner,Converter=new Avalonia.Data.Converters.FuncValueConverter<Orientation,bool>(orientation=>orientation==Orientation.Vertical) });
        track.DecreaseButton = Name(new RepeatButton { Focusable = false }, "PART_PageUpButton", scope);
        track.IncreaseButton = Name(new RepeatButton { Focusable = false }, "PART_PageDownButton", scope);
        CuiPropertyPresentation.ConfigurePart(track.DecreaseButton,CuiPropertyPresentation.TemplatePart.RailButton);
        CuiPropertyPresentation.ConfigurePart(track.IncreaseButton,CuiPropertyPresentation.TemplatePart.RailButton);
        return track;
    }

    private static Control ScrollThumbFace(Thumb owner, ScrollBar bar)
    {
        var face = Frame(owner);
        face.Name = "CuiScrollThumbFace";
        face.HorizontalAlignment = HorizontalAlignment.Center;
        face.VerticalAlignment = VerticalAlignment.Center;
        // Transparent outer paint preserves the complete native drag target.
        var hit = new Panel { Background = Brushes.Transparent, Children = { face } };
        var subscriptions = new List<IDisposable>();
        void Refresh()
        {
            var size = owner.TryFindResource("CuiScrollBarSize", out var rail) && rail is double value ? value : 12;
            var thickness = owner.TryFindResource("CuiScrollThumbThickness", out var scoped) && scoped is double desired
                ? Math.Clamp(desired, 1, size) : size;
            if (owner.TryFindResource("CuiHighContrast", out var high) && high is true) thickness = size;
            face.Width = bar.Orientation == Orientation.Vertical ? thickness : double.NaN;
            face.Height = bar.Orientation == Orientation.Horizontal ? thickness : double.NaN;
            face.HorizontalAlignment = bar.Orientation == Orientation.Vertical ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            face.VerticalAlignment = bar.Orientation == Orientation.Horizontal ? VerticalAlignment.Center : VerticalAlignment.Stretch;
        }
        hit.AttachedToVisualTree += (_, _) =>
        {
            if (subscriptions.Count != 0) return;
            foreach (var key in new[] { "CuiScrollBarSize", "CuiScrollThumbThickness", "CuiHighContrast" })
                subscriptions.Add(owner.GetResourceObservable(key).Subscribe(new TemplateValueObserver(_ => Refresh())));
            subscriptions.Add(bar.GetObservable(Avalonia.Controls.Primitives.ScrollBar.OrientationProperty).Subscribe(new TemplateValueObserver<Orientation>(_ => Refresh())));
            Refresh();
        };
        hit.DetachedFromVisualTree += (_, _) =>
        {
            foreach (var subscription in subscriptions) subscription.Dispose();
            subscriptions.Clear();
        };
        Refresh();
        return hit;
    }

    private static Control Slider(Slider owner, INameScope scope)
    {
        var spectrum = owner.Classes.Contains("cui-spectrum");
        var thumb = new Thumb();
        CuiPropertyPresentation.ConfigurePart(thumb, spectrum
            ? CuiPropertyPresentation.TemplatePart.SpectrumThumb : CuiPropertyPresentation.TemplatePart.SliderThumb);
        var track = Name(new Track { Thumb = thumb }, "PART_Track", scope);
        Bind(track, Track.MinimumProperty, owner, "Minimum"); Bind(track, Track.MaximumProperty, owner, "Maximum");
        Bind(track, Track.ValueProperty, owner, "Value", true);
        Bind(track, Track.OrientationProperty, owner, "Orientation"); Bind(track, Track.IsDirectionReversedProperty, owner, "IsDirectionReversed");
        track.DecreaseButton = Name(new RepeatButton { Focusable = false }, "PART_DecreaseButton", scope);
        track.IncreaseButton = Name(new RepeatButton { Focusable = false }, "PART_IncreaseButton", scope);
        CuiPropertyPresentation.ConfigurePart(track.DecreaseButton,CuiPropertyPresentation.TemplatePart.RailButton);
        CuiPropertyPresentation.ConfigurePart(track.IncreaseButton,CuiPropertyPresentation.TemplatePart.RailButton);
        if (spectrum)
            return new Panel { Children = { new CuiSpectrumRail(owner, thumb) { IsHitTestVisible = false }, track } };
        var rail = new SliderRail(owner, thumb) { IsHitTestVisible = false };
        Resource(rail, TemplatedControl.CornerRadiusProperty, "CuiRailRadius");
        Resource(rail, TemplatedControl.BackgroundProperty, "CuiSliderTrackBrush");
        Resource(rail, TemplatedControl.BorderBrushProperty, "CuiAccentPrimaryBrush");
        return new Panel { Children = { rail, track } };
    }

    // The native Track positions the thumb, handles dragging and preserves range automation.
    // Paint its actual centre so fractional values, reversed and vertical sliders stay aligned.
    private sealed class SliderRail(Slider owner, Thumb thumb) : TemplatedControl
    {
        static SliderRail() => AffectsRender<SliderRail>(BackgroundProperty, BorderBrushProperty, CornerRadiusProperty);

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs args)
        {
            base.OnAttachedToVisualTree(args);
            thumb.PropertyChanged += ThumbChanged;
            owner.PropertyChanged += DirectionChanged;
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs args)
        {
            thumb.PropertyChanged -= ThumbChanged;
            owner.PropertyChanged -= DirectionChanged;
            base.OnDetachedFromVisualTree(args);
        }

        private void ThumbChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
        {
            if (change.Property == BoundsProperty) InvalidateVisual();
        }

        private void DirectionChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
        {
            if (change.Property == Avalonia.Controls.Slider.OrientationProperty || change.Property == Avalonia.Controls.Slider.IsDirectionReversedProperty)
                InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            var vertical = owner.Orientation == Orientation.Vertical;
            var width = Bounds.Width;
            var height = Bounds.Height;
            var thickness = Math.Min(CornerRadius.TopLeft * 2, vertical ? width : height);
            if (width <= 0 || height <= 0 || thickness <= 0) return;
            var bounds = vertical ? new Rect((width - thickness) / 2, 0, thickness, height)
                                  : new Rect(0, (height - thickness) / 2, width, thickness);
            var pill = new RoundedRect(bounds, thickness / 2);
            context.DrawRectangle(Background, null, pill);
            var centre = thumb.Bounds.Center;
            var reverse = owner.IsDirectionReversed;
            var filled = vertical
                ? (reverse ? new Rect(0, 0, width, centre.Y) : new Rect(0, centre.Y, width, Math.Max(0, height - centre.Y)))
                : (reverse ? new Rect(centre.X, 0, Math.Max(0, width - centre.X), height) : new Rect(0, 0, centre.X, height));
            using (context.PushClip(pill))
                context.DrawRectangle(BorderBrush, null, filled);
        }
    }

    private static ItemsPresenter ItemPresenter(ItemsControl owner, INameScope scope)
    {
        var presenter = Name(new ItemsPresenter(), "PART_ItemsPresenter", scope);
        Bind(presenter, ItemsPresenter.ItemsPanelProperty, owner, "ItemsPanel");
        return presenter;
    }
    private static Control Items(ItemsControl owner, INameScope scope) => Frame(owner,
        owner is Menu ? ItemPresenter(owner, scope) : new ScrollViewer { Content = ItemPresenter(owner, scope) });

    private static Border ToolTipFrame(ToolTip owner, INameScope scope)
    {
        var copy = Presenter(owner, scope);
        copy.TextWrapping = TextWrapping.Wrap;
        copy.TextTrimming = TextTrimming.CharacterEllipsis;
        copy.MaxLines = 5;
        copy.FontWeight = FontWeight.Medium;
        copy.Bind(ContentPresenter.ForegroundProperty, owner.GetResourceObservable("CuiTooltipTextBrush"));
        copy.Bind(ContentPresenter.FontFamilyProperty, owner.GetResourceObservable("CuiInterfaceFontFamily"));
        copy.Bind(ContentPresenter.FontSizeProperty, owner.GetResourceObservable("CuiFontSizeCaption"));
        copy.Bind(Control.MaxWidthProperty, owner.GetResourceObservable("CuiTooltipMaxWidth"));
        var frame = new CuiMaterialBorder { Child = copy, IsHitTestVisible = false };
        frame.Bind(Border.BackgroundProperty, owner.GetResourceObservable("CuiTooltipBrush"));
        frame.Bind(Border.CornerRadiusProperty, owner.GetResourceObservable("CuiTooltipRadius"));
        frame.Bind(Border.PaddingProperty, owner.GetResourceObservable("CuiTooltipPadding"));
        frame.Bind(Border.BorderBrushProperty, owner.GetResourceObservable("CuiTooltipTextBrush"));
        frame.Bind(Border.BorderThicknessProperty, owner.GetResourceObservable("CuiTooltipBorder"));
        frame.Bind(Border.BoxShadowProperty, owner.GetResourceObservable("CuiTooltipShadow"));
        frame.Bind(Control.MarginProperty, owner.GetResourceObservable("CuiTooltipMargin"));
        return frame;
    }

    private static Border PopupFrame(Control owner, Control content)
    {
        var frame = new CuiMaterialBorder { Child = content };
        // Explicit popup scope borrows the owner's canonical resources, not a donor popup theme.
        frame.Bind(Border.BackgroundProperty, owner.GetResourceObservable("CuiPopupSurfaceBrush"));
        frame.Bind(Border.BorderBrushProperty, owner.GetResourceObservable("CuiPopupBorderBrush"));
        frame.Bind(Border.CornerRadiusProperty, owner.GetResourceObservable("CuiMenuRadius"));
        CuiSelectPresentation.SizeMenu(owner, frame);
        frame.Bind(Border.PaddingProperty, owner.GetResourceObservable("CuiPopupPadding"));
        frame.Bind(Border.BorderThicknessProperty, owner.GetResourceObservable("CuiControlBorderWidth"));
        frame.Bind(Border.BoxShadowProperty, owner.GetResourceObservable("CuiPopupShadow"));
        // Reserve the rendered shadow's actual extents inside the popup host;
        // otherwise native and browser popup roots clip it to a hard rectangle.
        frame.Bind(Control.MarginProperty, owner.GetResourceObservable("CuiPopupShadowMargin"));
        return frame;
    }

    private static void AlignDropdownContent(TemplatedControl owner, ContentPresenter presenter,
        TextBlock? placeholder = null, TextBox? editable = null)
    {
        // Selects, selectable rows and tab headers share the content alignment properties.
        // Use defaults only when no authored or styled value owns the property.
        var horizontal = ContentControl.HorizontalContentAlignmentProperty;
        var vertical = ContentControl.VerticalContentAlignmentProperty;
        void Align()
        {
            var x = owner.IsSet(horizontal) ? owner.GetValue(horizontal) : HorizontalAlignment.Left;
            var y = owner.IsSet(vertical) ? owner.GetValue(vertical) : VerticalAlignment.Center;
            presenter.HorizontalContentAlignment = x;
            presenter.VerticalContentAlignment = y;
            if (placeholder is not null)
            {
                placeholder.HorizontalAlignment = x;
                placeholder.VerticalAlignment = y;
            }
            if (editable is not null)
            {
                editable.VerticalContentAlignment = y;
                editable.TextAlignment = x switch
                {
                    HorizontalAlignment.Center => TextAlignment.Center,
                    HorizontalAlignment.Right => TextAlignment.Right,
                    _ => TextAlignment.Left
                };
            }
        }
        owner.PropertyChanged += (_, change) =>
        {
            if (change.Property == horizontal || change.Property == vertical) Align();
        };
        Align();
    }

    private static Avalonia.Controls.Shapes.Path SelectionMark()
    {
        var mark = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M 2,8 L 6.25,12.25 L 14,4"),
            Width = 16, Height = 16, StrokeThickness = 1.9, StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center, Focusable = false, IsHitTestVisible = false
        };
        Resource(mark, Avalonia.Controls.Shapes.Shape.StrokeProperty, "CuiTextBrush");
        return mark;
    }

    private static Control Select(ComboBox owner, INameScope scope)
    {
        var row = new Grid { ColumnDefinitions = new("*,Auto") };
        var selected = Name(new CommandPresenter { TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, FontWeight = FontWeight.SemiBold },
            "PART_CuiSelectionDisplay", scope);
        Bind(selected, ContentPresenter.ContentProperty, owner, "SelectionBoxItem");
        Bind(selected, ContentPresenter.ContentTemplateProperty, owner, "SelectionBoxItemTemplate");
        // Padding is interior to the selection slot. A vertical margin here
        // counted the inset a second time during ContentPresenter layout.
        Bind(selected, ContentPresenter.PaddingProperty, owner, "Padding");
        row.Children.Add(selected);
        var placeholder=Name(new TextBlock { FontWeight = FontWeight.SemiBold }, "PART_CuiSelectionPlaceholder", scope);Bind(placeholder,TextBlock.TextProperty,owner,"PlaceholderText");
        Resource(placeholder,TextBlock.ForegroundProperty,"CuiTextSoftBrush");Bind(placeholder,Control.MarginProperty,owner,"Padding");row.Children.Add(placeholder);
        var editable=Name(new TextBox(),"PART_EditableTextBox",scope);Bind(editable,TextBox.TextProperty,owner,"Text",true);
        Bind(editable,TextBox.PlaceholderTextProperty,owner,"PlaceholderText");row.Children.Add(editable);
        AlignDropdownContent(owner, selected, placeholder, editable);
        void SelectMode() {selected.IsVisible=!owner.IsEditable;editable.IsVisible=owner.IsEditable;placeholder.IsVisible=!owner.IsEditable&&owner.SelectedIndex<0;}
        owner.PropertyChanged+=(_,change)=> { if(change.Property.Name is "IsEditable" or "SelectedIndex") SelectMode(); };SelectMode();
        // The disclosure is part of the selector, with no second toggle
        // control, focus stop or independent selected/hover background.
        var chevron = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M 1,3.5 L 6,8.5 L 11,3.5"),
            Width = 12, Height = 12, Margin = new Thickness(5, 0, 13, 0),
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            StrokeThickness = 1.65, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
            IsHitTestVisible = false, RenderTransformOrigin = RelativePoint.Center
        };
        var rotation = new RotateTransform();
        chevron.RenderTransform = rotation;
        void UpdateChevron() => rotation.Angle = owner.IsDropDownOpen ? 180 : 0;
        owner.PropertyChanged += (_, change) =>
        {
            if (change.Property == ComboBox.IsDropDownOpenProperty) UpdateChevron();
        };
        UpdateChevron();
        Resource(chevron, Avalonia.Controls.Shapes.Shape.StrokeProperty, "CuiTextSoftBrush");
        Grid.SetColumn(chevron, 1);
        row.Children.Add(chevron);
        var popup = Name(new Popup
        {
            PlacementTarget = owner,
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            IsLightDismissEnabled = true,
            // A select is non-modal: the outside gesture belongs to the clicked control.
            // The popup still owns all pointer input within the choices themselves.
            OverlayDismissEventPassThrough = true,
        }, "PART_Popup", scope);
        _ = new CuiPopupOwnerLifetime(popup);
        CuiPopupPresentation.RequestTransparency(popup);
        popup.Bind(Popup.HorizontalOffsetProperty, owner.GetResourceObservable("CuiPopupHorizontalOffset"));
        popup.Bind(Popup.VerticalOffsetProperty, owner.GetResourceObservable("CuiPopupVerticalOffset"));
        Bind(popup, Popup.IsOpenProperty, owner, "IsDropDownOpen", true);
        popup.Child = PopupFrame(owner, new ScrollViewer { Content = ItemPresenter(owner, scope) }); row.Children.Add(popup);
        var frame = Frame(owner, row);
        AttachAdaptiveDropdownSurface(owner, frame);
        return frame;
    }

    private static void AttachAdaptiveDropdownSurface(ComboBox owner, Border frame)
    {
        void Refresh()
        {
            if (owner.IsSet(TemplatedControl.BackgroundProperty)) return;
            var bg = ResolveAncestorSolidBackground(owner);
            if (bg is not { } color) return;
            var lum = (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255d;
            // Prefer lighter when the surface behind the dropdown is not already white/near-white;
            // darken subtly when the surface is white or super-light so the dropdown always reads cleanly.
            var adapted = lum >= 0.90
                ? BlendColor(color, Colors.Black, 0.055)
                : BlendColor(color, Colors.White, lum < 0.35 ? 0.085 : 0.78);
            frame.Background = new SolidColorBrush(adapted);
        }

        owner.AttachedToVisualTree += (_, _) =>
        {
            Refresh();
            Avalonia.Threading.Dispatcher.UIThread.Post(Refresh, Avalonia.Threading.DispatcherPriority.Loaded);
        };
        owner.ActualThemeVariantChanged += (_, _) => Refresh();
        owner.ResourcesChanged += (_, _) => Refresh();
    }

    private static Color? ResolveAncestorSolidBackground(Visual start)
    {
        for (var current = Avalonia.VisualTree.VisualExtensions.GetVisualParent(start); current is not null; current = Avalonia.VisualTree.VisualExtensions.GetVisualParent(current))
        {
            IBrush? brush = current switch
            {
                CuiContainerControl c => c.Background,
                Border b => b.Background,
                Panel p => p.Background,
                TemplatedControl tc => tc.Background,
                _ => null
            };
            if (brush is ISolidColorBrush solid && solid.Color.A >= 200)
                return solid.Color;
        }
        return null;
    }

    private static Color BlendColor(Color from, Color to, double amount)
    {
        var t = Math.Clamp(amount, 0, 1);
        return Color.FromArgb(
            255,
            (byte)Math.Round(from.R + (to.R - from.R) * t),
            (byte)Math.Round(from.G + (to.G - from.G) * t),
            (byte)Math.Round(from.B + (to.B - from.B) * t));
    }

    private static Control MenuItem(MenuItem owner, INameScope scope)
    {
        if (!owner.IsTopLevel) CuiPropertyPresentation.ConfigurePart(owner, CuiPropertyPresentation.TemplatePart.FloatingMenuItem);
        var row = new Grid { ColumnDefinitions = new(owner.IsTopLevel ? "*" : "20,*,Auto,10"), ColumnSpacing = owner.IsTopLevel ? 0 : 10 };
        // Padding belongs to the entire row, so icons, labels and shortcuts share
        // a single alignment and target. Nested buttons do not draw extra boxes.
        Bind(row, Control.MarginProperty, owner, "Padding");
        var header = Presenter(owner, scope, "PART_HeaderPresenter", "Header");
        // Top-level menus share a bounded row with document controls. An
        // ellipsis belongs in the label's slot, before the disclosure icon.
        if (owner.IsTopLevel)
        {
            header.TextTrimming = TextTrimming.CharacterEllipsis;
            header.MaxLines = 1;
        }
        header.Padding = new Thickness(0);
        Grid.SetColumn(header, owner.IsTopLevel ? 0 : 1); row.Children.Add(header);
        var check = SelectionMark();
        // A menu template can exist before the popup supplies its text brush.
        // A radio dot must follow that brush through attach and theme changes.
        var filledMark = false;
        check.PropertyChanged += (_, change) =>
        {
            if (filledMark && change.Property == Avalonia.Controls.Shapes.Shape.StrokeProperty)
                check.Fill = check.Stroke;
        };
        row.Children.Add(check);
        var iconImage = new Image { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        Bind(iconImage, Image.SourceProperty, owner, "Icon"); row.Children.Add(iconImage);
        var iconContent = new ContentPresenter
        {
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        row.Children.Add(iconContent);
        // The text form of the icon slot: a colour emoji or another glyph cannot be carried by an image, and
        // an entity mark may be exactly that. It shares the slot, the sizing and the non-hit-testable role of
        // the image form so the two cannot disagree about layout.
        var iconGlyph = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Focusable = false,
        };
        Bind(iconGlyph, TextBlock.TextProperty, owner, "IconGlyph");
        Resource(iconGlyph, TextBlock.ForegroundProperty, "CuiTextBrush");
        Grid.SetColumn(iconGlyph, 0); row.Children.Add(iconGlyph);
        TextBlock? shortcut = null;
        var arrow = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(owner.IsTopLevel ? "M1 1 L5 5 L9 1" : "M1 1 L5 5 L1 9"),
            Width = owner.IsTopLevel ? 10 : 6, Height = owner.IsTopLevel ? 6 : 10,
            StrokeThickness = 1.6, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false
        };
        Resource(arrow, Avalonia.Controls.Shapes.Shape.StrokeProperty, "CuiTextSoftBrush");
        if (!owner.IsTopLevel)
        {
            shortcut = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            Bind(shortcut, TextBlock.TextProperty, owner, "InputGesture");
            Resource(shortcut, TextBlock.ForegroundProperty, "CuiTextSoftBrush");
            Grid.SetColumn(shortcut, 2); row.Children.Add(shortcut);
            arrow.IsVisible = owner.Items.Count > 0;
            Grid.SetColumn(arrow, 3); row.Children.Add(arrow);
        }
        else
        {
            arrow.IsVisible = false;
            arrow.Margin = new Thickness(6, 0, 0, 0);
            row.Children.Add(arrow);
        }
        void UpdateRow()
        {
            var iconOnly = owner is CuiMenuItem { IconOnly: true };
            var hasImage = owner.Icon is Avalonia.Media.IImage;
            var hasGlyph = owner is CuiMenuItem glyphOwner && glyphOwner.HasIconGlyph;
            var hasToggle = !owner.IsTopLevel && owner.ToggleType != MenuItemToggleType.None;
            var hasIcon = owner.Icon is not null || hasGlyph;
            var trailingCheck = !owner.IsTopLevel && !iconOnly && hasToggle && hasIcon && owner.Items.Count == 0;
            var checkOverIcon = !trailingCheck && (iconOnly || hasIcon);
            var hasHeader = !string.IsNullOrEmpty(owner.Header?.ToString());
            // Keep explicit icon-only or labelless top-level image items icon-only,
            // while allowing non-icon-only top-level menu triggers (such as the address
            // mode switcher) to show their icon, label and disclosure chevron together.
            var labelVisible = !((hasImage && (iconOnly || (owner.IsTopLevel && !hasHeader))) || (hasGlyph && iconOnly));
            var topLevelPair = owner.IsTopLevel && labelVisible && (hasImage || hasGlyph);
            var topLevelChevron = topLevelPair && owner.Items.Count > 0;
            row.ColumnDefinitions = new(owner.IsTopLevel
                ? (topLevelChevron ? "Auto,*,Auto" : topLevelPair ? "Auto,*" : "*")
                : (trailingCheck ? "24,*,Auto,22" : "20,*,Auto,10"));
            Grid.SetColumn(header, owner.IsTopLevel ? (topLevelPair ? 1 : 0) : (iconOnly ? 0 : 1));
            Grid.SetColumn(check, trailingCheck ? 3 : 0);
            Grid.SetColumn(iconImage, 0);
            Grid.SetColumn(iconContent, 0);
            check.HorizontalAlignment = checkOverIcon ? HorizontalAlignment.Right : HorizontalAlignment.Center;
            check.VerticalAlignment = checkOverIcon ? VerticalAlignment.Top : VerticalAlignment.Center;
            check.Margin = checkOverIcon ? new Thickness(2) : trailingCheck ? new Thickness(6, 0, 0, 0) : new Thickness(0);
            var explicitIconSize = owner is CuiMenuItem { IconSize: { } size } ? size : double.NaN;
            var menuIcon = owner.TryFindResource("CuiMenuIconSize", out var measure) && measure is double pixels ? pixels : 18;
            iconImage.Width = iconImage.Height = double.IsNaN(explicitIconSize) ? iconOnly ? 36 : menuIcon : explicitIconSize;
            iconImage.Margin = topLevelPair ? new Thickness(0, 0, 6, 0) : trailingCheck ? new Thickness(0, 0, 4, 0) : new Thickness(0);
            iconContent.Width = iconContent.Height = explicitIconSize;
            // Same size rule as the image form. The glyph is not height-clipped, because a colour emoji is
            // taller than a line box and clipping it would cut the mark the owner chose.
            iconGlyph.FontSize = double.IsNaN(explicitIconSize) ? (iconOnly ? 36 : 20) : explicitIconSize;
            iconGlyph.Width = iconGlyph.Height = double.IsNaN(explicitIconSize) ? (iconOnly ? 36 : 20) : explicitIconSize;
            iconImage.IsVisible = hasImage && !hasGlyph;
            iconContent.IsVisible = !hasImage && owner.Icon is not null && !hasGlyph;
            iconContent.Content = iconContent.IsVisible ? owner.Icon : null;
            iconGlyph.IsVisible = hasGlyph;
            iconGlyph.Margin = topLevelPair ? new Thickness(0, 0, 6, 0) : trailingCheck ? new Thickness(0, 0, 4, 0) : new Thickness(0);
            check.IsVisible = hasToggle && owner.IsChecked;
            filledMark = !trailingCheck && owner.ToggleType == MenuItemToggleType.Radio;
            check.Data = filledMark
                ? Geometry.Parse("M8 4 A4 4 0 1 0 8 12 A4 4 0 1 0 8 4")
                : Geometry.Parse("M 2,8 L 6.25,12.25 L 14,4");
            check.Fill = filledMark ? check.Stroke : null;
            header.IsVisible = labelVisible;
            if (shortcut is not null)
            {
                Grid.SetColumn(shortcut, 2);
                shortcut.IsVisible = !iconOnly;
            }
            if (arrow is not null)
            {
                Grid.SetColumn(arrow, owner.IsTopLevel ? 2 : 3);
                arrow.IsVisible = owner.IsTopLevel ? topLevelChevron : !iconOnly && owner.Items.Count > 0;
            }
        }
        owner.PropertyChanged += (_, change) =>
        {
            if (change.Property == Avalonia.Controls.MenuItem.IconProperty || change.Property == Avalonia.Controls.MenuItem.HeaderProperty || change.Property == CuiMenuItem.IconGlyphProperty || change.Property == CuiMenuItem.IconOnlyProperty || change.Property == CuiMenuItem.IconSizeProperty
                || change.Property == Avalonia.Controls.MenuItem.ToggleTypeProperty
                || change.Property == Avalonia.Controls.MenuItem.IsCheckedProperty) UpdateRow();
        };
        UpdateRow();
        var popup = Name(new Popup { PlacementTarget = owner, Placement = owner.IsTopLevel ? PlacementMode.BottomEdgeAlignedLeft : PlacementMode.RightEdgeAlignedTop, IsLightDismissEnabled = false }, "PART_Popup", scope);
        CuiPopupOwnerLifetime.ConfigureMenu(popup);
        popup.Bind(Popup.HorizontalOffsetProperty, owner.GetResourceObservable(owner.IsTopLevel ? "CuiPopupHorizontalOffset" : "CuiSubmenuHorizontalOffset"));
        popup.Bind(Popup.VerticalOffsetProperty, owner.GetResourceObservable(owner.IsTopLevel ? "CuiPopupVerticalOffset" : "CuiSubmenuVerticalOffset"));
        Bind(popup, Popup.IsOpenProperty, owner, "IsSubMenuOpen", true);
        popup.Child = PopupFrame(owner, new ScrollViewer { Content = ItemPresenter(owner, scope) }); row.Children.Add(popup);
        return Frame(owner, row);
    }

    private static Control Tabs(TabControl owner, INameScope scope)
    {
        var root = new Grid { RowDefinitions = new("Auto,*") };
        root.Children.Add(ItemPresenter(owner, scope));
        var content = Name(new ContentPresenter(), "PART_SelectedContentHost", scope); Grid.SetRow(content,1);
        Bind(content, ContentPresenter.ContentProperty, owner, "SelectedContent");
        Bind(content, ContentPresenter.ContentTemplateProperty, owner, "SelectedContentTemplate"); root.Children.Add(content);
        return Frame(owner, root);
    }

    private static Control TreeItem(TreeViewItem owner, INameScope scope)
    {
        var root = new StackPanel();
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        var toggle = new ToggleButton { Content = "›", Focusable = false }; Bind(toggle, ToggleButton.IsCheckedProperty, owner, "IsExpanded",true);
        header.Children.Add(toggle); header.Children.Add(Presenter(owner,scope,"PART_HeaderPresenter","Header")); root.Children.Add(header);
        var children = ItemPresenter(owner,scope); children.Margin = new(18,0,0,0); Bind(children, Control.IsVisibleProperty,owner,"IsExpanded"); root.Children.Add(children);
        return Frame(owner,root);
    }

    private static Control Numeric(NumericUpDown owner,INameScope scope)
    {
        var input=Name(new TextBox(),"PART_TextBox",scope); Bind(input,TextBox.TextProperty,owner,"Text",true);
        CuiPropertyPresentation.ConfigurePart(input,CuiPropertyPresentation.TemplatePart.EmbeddedInput);
        input.Bind(AutomationProperties.NameProperty, owner.GetObservable(AutomationProperties.NameProperty));
        input.Bind(AutomationProperties.HelpTextProperty, owner.GetObservable(AutomationProperties.HelpTextProperty));
        Bind(input,TextBox.IsReadOnlyProperty,owner,"IsReadOnly"); Bind(input,TextBox.PlaceholderTextProperty,owner,"PlaceholderText");
        var spinner=Name(new ButtonSpinner { Content=input },"PART_Spinner",scope);
        Bind(spinner,ButtonSpinner.AllowSpinProperty,owner,"AllowSpin");
        // The inner spinner must mirror the numeric field's own ShowButtonSpinner, or
        // the owner's "no steppers" setting reserves an arrow column over the value.
        Bind(spinner,ButtonSpinner.ShowButtonSpinnerProperty,owner,"ShowButtonSpinner");
        // The value input is a generic TextBox part, so its own CUI theme padding and
        // type size would otherwise win over the numeric field's compact authored
        // metrics. Project the field's metrics through the CUI store: an ordinary
        // Avalonia binding here loses to the part's theme values and left the value
        // in a 10 px box with a vertical scroll bar taking its width.
        void SyncValueMetrics()
        {
            CuiPropertyPresentation.Set(input, "Padding", owner.Padding,
                CuiPropertyLevel.Instance, "CUI numeric value metrics", 1);
            CuiPropertyPresentation.Set(input, "FontSize", owner.FontSize,
                CuiPropertyLevel.Instance, "CUI numeric value metrics", 1);
        }
        SyncValueMetrics();
        owner.PropertyChanged += (_, change) =>
        {
            if (change.Property.Name is "Padding" or "FontSize") SyncValueMetrics();
        };
        var row = new Grid { ColumnDefinitions = new("*,Auto"), Children = { spinner } };
        var invalid = ValidationMarker(owner, scope); invalid.Margin = new Thickness(8, 0, 8, 0);
        Grid.SetColumn(invalid, 1); row.Children.Add(invalid);
        return Frame(owner, row);
    }
    private static Control Spinner(ButtonSpinner owner,INameScope scope)
    {
        var root=new Grid { ColumnDefinitions=new("*,Auto") }; root.Children.Add(Presenter(owner,scope));
        var buttons=new StackPanel(); Grid.SetColumn(buttons,1);
        // ShowButtonSpinner is a real contract, not decoration: a dense numeric field
        // that turns the spinner off keeps its full width for the value text instead
        // of reserving an arrow column. Hiding the buttons also keeps their layout
        // and automation from taking space a hidden control should not own.
        buttons.Bind(Visual.IsVisibleProperty, new Binding("ShowButtonSpinner") { Source = owner });
        Control SpinArrow(bool up)
        {
            var arrow = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse(up ? "M 1,7 L 5,3 L 9,7" : "M 1,3 L 5,7 L 9,3"),
                Width = 10, Height = 10, StrokeThickness = 1.5,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            Resource(arrow, Avalonia.Controls.Shapes.Shape.StrokeProperty, "CuiTextBrush");
            return arrow;
        }
        var increase=Name(new RepeatButton { Content=SpinArrow(true),Focusable=false },"PART_IncreaseButton",scope);
        var decrease=Name(new RepeatButton { Content=SpinArrow(false),Focusable=false },"PART_DecreaseButton",scope);
        AutomationProperties.SetName(increase,"Increase value"); AutomationProperties.SetName(decrease,"Decrease value");
        CuiPropertyPresentation.ConfigurePart(increase,CuiPropertyPresentation.TemplatePart.SpinnerButton);
        CuiPropertyPresentation.ConfigurePart(decrease,CuiPropertyPresentation.TemplatePart.SpinnerButton);
        buttons.Children.Add(increase);buttons.Children.Add(decrease);root.Children.Add(buttons);return Frame(owner,root);
    }
    /// <summary>
    /// CUI-owned read-only determinate progress bar. The rail fill is theme-owned and the native
    /// ProgressBar automation peer exposes the determinate RangeValue (minimum/maximum/value,
    /// read-only). The backend RangeBase coercion is the source of truth for invalid numbers: a
    /// non-finite value is refused and the prior/default value is retained, and Maximum is forced
    /// >= Minimum. The template therefore paints a fill only for a finite, non-degenerate span and
    /// paints no fill (unknown) otherwise — it never fabricates a bar from a coerced unknown.
    /// </summary>
    private static Control Progress(ProgressBar owner,INameScope scope)
    {
        var progress=Name(new Border { HorizontalAlignment=HorizontalAlignment.Left, IsHitTestVisible=false },"PART_Indicator",scope);
        Resource(progress,Border.BackgroundProperty,"CuiAccentBrush");
        var track=new Border { ClipToBounds=true };
        Resource(track,Border.BackgroundProperty,"CuiProgressTrackBrush");
        track.Child=progress;
        // Round the ends fully and proportionately to the actual bar height, so a tall bar and a
        // short bar both get true full-round ends (a fixed radius tied to another control's size
        // would mis-round taller bars). Before layout the theme token is used as a fallback; once a
        // real size is known the live half-height radius wins, so the author-visible default and the
        // rendered geometry stay coherent.
        void RoundEnds()
        {
            var height = track.Bounds.Height;
            track.CornerRadius = height > 0
                ? new CornerRadius(height / 2)
                : owner.TryFindResource("CuiProgressTrackRadius", out var token) && token is CornerRadius fallback
                    ? fallback : new CornerRadius(0);
        }
        // The native ProgressBar peer reports the determinate range; keep that semantics truthful and
        // read-only (no write-back is offered for Progress). Only add a generic fallback description
        // when the author did not supply one, so an authored AccessibleDescription is never overwritten.
        if (string.IsNullOrEmpty(AutomationProperties.GetHelpText(owner)))
            AutomationProperties.SetHelpText(owner, "Usage progress (read-only)");
        void Update()
        {
            var span=owner.Maximum-owner.Minimum;
            var valid=double.IsFinite(owner.Value)&&double.IsFinite(owner.Minimum)&&double.IsFinite(owner.Maximum)&&span>0;
            var ratio=valid?Math.Clamp((owner.Value-owner.Minimum)/span,0d,1d):0d;
            // An indeterminate bar is an activity segment, never a fabricated percentage.
            // Keep it static so it is also appropriate for reduced-motion users.
            var desired=track.Bounds.Width*(owner.IsIndeterminate ? 0.28 : ratio);
            if(!double.IsFinite(desired)) desired=0;
            progress.HorizontalAlignment=owner.IsIndeterminate ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            progress.Width=desired;
            progress.IsVisible=(owner.IsIndeterminate || valid)&&desired>0;
        }
        owner.PropertyChanged+=(_,change)=>
        {
            if(change.Property==ProgressBar.ValueProperty||change.Property==ProgressBar.MinimumProperty||change.Property==ProgressBar.MaximumProperty||change.Property==ProgressBar.IsIndeterminateProperty) Update();
        };
        track.SizeChanged+=(_,_)=>{ RoundEnds(); Update(); };
        Update();
        return track;
    }
    private static Control Separator(Separator owner,INameScope scope)
    { var line=new Border { Height=1,Margin=new(9, 7) }; Resource(line,Border.BackgroundProperty,"CuiLineBrush"); return line; }
    private static Control Expander(Expander owner,INameScope scope)
    {
        var stack=new StackPanel(); var header=new ToggleButton(); Bind(header,ContentControl.ContentProperty,owner,"Header"); Bind(header,ToggleButton.IsCheckedProperty,owner,"IsExpanded",true);
        stack.Children.Add(header); var content=Presenter(owner,scope); Bind(content,Control.IsVisibleProperty,owner,"IsExpanded"); stack.Children.Add(content); return Frame(owner,stack);
    }
    private sealed class TemplateValueObserver(Action<object?> next) : IObserver<object?>
    {
        public void OnNext(object? value) => next(value);
        public void OnCompleted() { }
        public void OnError(Exception error) => throw error;
    }
    private sealed class TemplateValueObserver<T>(Action<T> next) : IObserver<T>
    {
        public void OnNext(T value) => next(value);
        public void OnCompleted() { }
        public void OnError(Exception error) => throw error;
    }

}
