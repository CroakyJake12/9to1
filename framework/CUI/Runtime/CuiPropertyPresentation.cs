using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Media;
using CakeOS.Cui.Themes;

namespace CakeOS.Cui.Runtime;

/// <summary>Internal backend projection of resolved CUI values. Native style priorities are never a CUI layer.</summary>
public static class CuiPropertyPresentation
{
    internal enum TemplatePart { ScrollBar, ScrollThumb, RailButton, SliderThumb, SpectrumThumb, SpinnerButton, DisclosureButton, EmbeddedInput, FloatingMenuItem }
    private static readonly ConditionalWeakTable<Control, Projection> Projections = new();
    public static CuiEffectivePropertyStore For(Control control) => Get(control).Store;
    internal static void UpdateViewport(CuiContainerControl control)
    {
        if (Projections.TryGetValue(control, out var projection)) projection.UpdateContentColumn();
    }
    /// <summary>Non-creating lookup for read-only diagnostics. Returns null when no projection has been attached.</summary>
    public static bool TryGetExisting(Control control, out CuiEffectivePropertyStore? store)
    {
        store = null;
        if (Projections.TryGetValue(control, out var projection))
        {
            store = projection.Store;
            return true;
        }
        return false;
    }
    public static void Attach(Control control,bool ownsTemplate=true)
    {
        var projection = Get(control,ownsTemplate);
        projection.AttachOptInHoverSurface();
    }
    internal static void ConfigurePart(Control control, TemplatePart part) => Get(control).ConfigurePart(part);

    // Called only by the ordinary CUI Button template, with its exact painting frame.
    // A specialised or unrelated renderer never acquires a different focus owner.
    internal static void BindCommandFocusFrame(Button owner, CuiMaterialBorder frame)
    {
        if (Projections.TryGetValue(owner, out var projection))
            projection.BindCommandFocusFrame(frame);
    }
    public static void Detach(Control control)
    { if (Projections.TryGetValue(control, out var projection)) { projection.Dispose(); Projections.Remove(control); } }
    /// <summary>True when the control is configured as a CUI embedded (compound-focus) input — the typed
    /// marker used to identify a surface's primary editable input without scanning for the first visible
    /// text box (which would be ambiguous when auxiliary inputs such as a search box are present).</summary>
    public static bool IsEmbeddedInput(Control control)
    {
        if (!Projections.TryGetValue(control, out var projection)) return false;
        return projection.IsEmbeddedInput;
    }
    // Track paging buttons and embedded edit boxes are hit targets owned by a
    // compound control. A separate hover wash would paint only part of its rail.
    internal static bool SuppressesTemplateHover(Control control) =>
        Projections.TryGetValue(control, out var projection) && projection.SuppressesTemplateHover;
    public static void Register(Control control, string name, Type valueType, object? builtInDefault, Action<object?> apply) =>
        Get(control).Register(name, valueType, builtInDefault, apply);
    /// <summary>Mark an input as embedded: it owns no inner hover/focus box; the outer compound control owns visible focus.</summary>
    public static void ConfigureCompoundFocus(Control control) => Get(control).SetCompoundFocus();
    public static void SetSelected(Control control, bool selected, string source = "CUI selected navigation") =>
        Get(control).Set("Selected", selected, CuiPropertyLevel.Instance, source, 0);
    private static Projection Get(Control control,bool ownsTemplate=true) => Projections.GetValue(control, target => new Projection(target,ownsTemplate));

    public static bool Set(Control control, string name, object? value, CuiPropertyLevel level, string source, long order = 0) =>
        Get(control).Set(name, value, level, source, order);
    public static bool Remove(Control control, string name, CuiPropertyLevel level, string source) =>
        Get(control).Store.Remove(Canonical(name), level, source);

    public static bool TrySetLiteral(Control control, string name, string value, CuiPropertyLevel level, string source, long order = 0, CakeOS.Cui.Language.CuiSourceSpan? sourceSpan = null)
    {
        var projection = Get(control);
        var property = projection.Property(name);
        var valueType = property?.PropertyType ?? (projection.Store.Contains(Canonical(name)) ? projection.Store.Resolve(Canonical(name)).ValueType : null);
        if (valueType is null) return false;
        var type = Nullable.GetUnderlyingType(valueType) ?? valueType;
        object? parsed;
        if (type == typeof(string) || type == typeof(object)) parsed = value;
        else if (typeof(IBrush).IsAssignableFrom(type)) parsed = CuiControlLoader.ParseBrush(value,
            sourceSpan ?? CakeOS.Cui.Language.CuiSourceSpan.At("runtime.cui", 1, 1));
        else if (type == typeof(Thickness)) parsed = Thickness.Parse(value);
        else if (type == typeof(CornerRadius)) parsed = CornerRadius.Parse(value);
        else if (type == typeof(FontFamily)) parsed = Themes.Fonts.CuiFontLibrary.TryResolve(value, out var face)
            ? face : new FontFamily(value);
        else if (type == typeof(FontWeight)) parsed = Enum.Parse<FontWeight>(value,true);
        else if (type == typeof(double)) parsed = value.Equals("Auto", StringComparison.OrdinalIgnoreCase) ? double.NaN : double.Parse(value, CultureInfo.InvariantCulture);
        else if (type == typeof(bool)) parsed = bool.Parse(value);
        else if (type == typeof(TextTrimming)) parsed = TextTrimming.Parse(value);
        else if (type == typeof(int)) parsed = int.Parse(value, CultureInfo.InvariantCulture);
        // Optional numeric inputs can clear a previous value. Preserve that
        // distinction from an explicit zero in the typed property store.
        else if (control is NumericUpDown && property == NumericUpDown.ValueProperty &&
            valueType == typeof(decimal?) && string.IsNullOrWhiteSpace(value)) parsed = null;
        else if (type == typeof(decimal)) parsed = decimal.Parse(value, CultureInfo.InvariantCulture);
        else if (type == typeof(char)) parsed = value.Length == 1 ? value[0] : throw new FormatException("A CUI character requires exactly one character.");
        else if (type.IsEnum) parsed = Enum.Parse(type, value, true);
        else return false;
        return projection.Set(name, parsed, level, source, order);
    }

    private static string Canonical(string name) => name.Replace("-", string.Empty, StringComparison.Ordinal).ToLowerInvariant() switch
    {
        "color" or "foreground" => "Foreground", "bordercolor" or "borderbrush" => "BorderColor",
        "borderwidth" or "borderthickness" => "BorderWidth", "checked" or "ischecked" => "Checked",
        _ => name.Replace("-", string.Empty, StringComparison.Ordinal)
    };

    private sealed class Projection : IDisposable
    {
        private Border? _focusRing;
        private WeakReference<CuiMaterialBorder>? _commandFocusFrame;
        private CuiInputFocusRequest? _focusRequest;
        private bool _selectOnFocusRequest;
        private readonly Control _control;
        private CuiHoverFeedback? _optInHoverSurface;
        private readonly Dictionary<string, AvaloniaProperty> _mapped = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Action<object?>> _custom = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<AvaloniaProperty, IDisposable> _nativeFences = [];
        private readonly Dictionary<string, object?> _resources = new(StringComparer.Ordinal);
        private readonly List<IDisposable> _subscriptions = [];
        private bool _applying;
        private bool _selected;
        private bool _dragging;
        private bool _compoundFocus;
        /// <summary>True once the control is configured as an embedded (compound-focus) input.</summary>
        public bool IsEmbeddedInput => _compoundFocus;
        public bool SuppressesTemplateHover => _compoundFocus ||
            _part is TemplatePart.RailButton or TemplatePart.ScrollBar or TemplatePart.EmbeddedInput;
        private bool _chromeless;
        private CuiFontRole _fontRole;
        private CuiSelectionRole _selectionRole;
        private CuiAccentRole _accentRole;
        private CuiCustomFonts? _customFonts;
        private double _customFontScale = 1;
        private double _interfaceScale = 1;
        private bool _followWidth, _observingWidth;
        private double _columnFactor = 1;
        private HashSet<string>? _interfaceMetrics;
        private double? _roundnessPercent;
        private TemplatePart? _part;
        public CuiEffectivePropertyStore Store { get; } = new();

        private bool UsesCommandFocusAdorner =>
            !_compoundFocus && _part is null &&
            _control is Button and not (CheckBox or RadioButton or ToggleSwitch or RepeatButton);

        public void BindCommandFocusFrame(CuiMaterialBorder frame)
        {
            if (!UsesCommandFocusAdorner) return;
            _commandFocusFrame = new WeakReference<CuiMaterialBorder>(frame);
            if (_focusRing is CuiCommandFocusAdorner command)
                command.BindFrame(frame);
        }

        public void SetCompoundFocus()
        {
            _compoundFocus = true;
            // The generic embedded-input role selects the canonical template part and suppresses
            // every independent inner background/border/hover/focus decoration; the outer compound
            // control owns visible focus and validation.
            ConfigurePart(TemplatePart.EmbeddedInput);
            // Clear the independently installed FocusAdorner through the CUI effective-property
            // store at overlay precedence. A raw native LocalValue loses to this projection's own
            // Animation-priority write, so the null must win here in the typed store.
            Set("FocusAdorner", null, CuiPropertyLevel.Overlay, "CUI embedded input", -100);
            // A compound-focus embedded input preserves its REAL selection while focus moves to the
            // owned toolbar/menu (the pinned native TextBox otherwise clears it in OnLostFocus).
            // This is the generic backend capability of the embedded/compound role, applied through
            // the typed store; no app-specific selection cache is introduced.
            if (_control is TextBox)
                Set("ClearSelectionOnLostFocus", false, CuiPropertyLevel.Overlay, "CUI embedded input", -100);
        }
        public Projection(Control control,bool ownsTemplate)
        {
            _control = control;
            Store.Changed += (_, property) => Apply(property);
            control.PropertyChanged += NativeChanged;
            Register("Selected", typeof(bool), false, value => { _selected = value is true; UpdateState(); });
            if (control is CuiContainerControl)
                Register("FollowContentWidth", typeof(bool), false, value =>
                {
                    if (_followWidth == (value is true)) return;
                    _followWidth = value is true;
                    if (_followWidth && !_observingWidth)
                    {
                        _observingWidth = true;
                        WatchCustom(CuiContentWidth.ResourceKey, UpdateColumnWidth);
                    }
                    else UpdateColumnWidth(_resources.GetValueOrDefault(CuiContentWidth.ResourceKey));
                    UpdateContentColumn();
                });
            if(!ownsTemplate)return; // Specialised renderer owns its content; CUI supplies its declared outer chrome separately.
            if (control is TextBox or NumericUpDown or ToggleButton or Slider or CuiResizeInput or ComboBox or ListBox)
            {
                Register("SelectOnFocusRequest", typeof(bool), false, value => _selectOnFocusRequest = value is true);
                Register("FocusRequested", typeof(bool), false, value =>
                {
                    if (value is true)
                        (_focusRequest ??= new CuiInputFocusRequest(control, () => _selectOnFocusRequest)).SetRequested(true);
                    else _focusRequest?.SetRequested(false);
                });
            }
            if(control is TemplatedControl)
            {
                if (!CuiControlTemplates.TryGet(control.GetType(),out var template))
                    throw new InvalidOperationException($"CUI_TEMPLATE_MISSING: ordinary control '{control.GetType().FullName}' has no CUI-owned template. Register its canonical adapter or host specialised content through Object.");
                Set("Template",template,CuiPropertyLevel.BuiltIn,"CUI-owned control template",0);
            }
            var interactive = control is Button or TextBox or SelectingItemsControl or ListBoxItem or RangeBase or MenuItem or Thumb or NumericUpDown;
            Watch("CuiInterfaceFontFamily", "FontFamily");
            Watch("CuiFontWeightBody", "FontWeight");
            Watch("CuiFontSizeBody", "FontSize");
            // Atlas v5.2 owner density roles. Reading one role weight is a
            // semantic font projection, never a new element property: the role
            // re-resolves when the active theme republishes it.
            foreach (var densityRole in CuiAtlasDensityRoles.WeightedRoles)
                WatchCustom(CuiAtlasDensityRoles.ResourceKey(densityRole), _ => RefreshFontRole());
            Register("FontRole", typeof(CuiFontRole), CuiFontRole.Main, value =>
            { _fontRole = (CuiFontRole)value!; RefreshFontRole(); });
            WatchCustom("CuiRoleFontFamilies", _ => RefreshFontRole());
            WatchCustom("CuiCustomTypography", value => { _customFonts = value as CuiCustomFonts; RefreshFontRole(); });
            WatchCustom("CuiCustomFontScale", value => { _customFontScale = value is double scale ? scale : 1; RefreshFontRole(); });
            if (control is Button)
            {
                Register("SelectionRole", typeof(CuiSelectionRole), CuiSelectionRole.Default, value =>
                {
                    _selectionRole = (CuiSelectionRole)value!;
                    if (!Enum.IsDefined(_selectionRole)) throw new ArgumentOutOfRangeException(nameof(value));
                    UpdateState();
                });
                WatchCustom("CuiTheme", _ => UpdateState());
                WatchCustom("CuiHighContrast", _ => UpdateState());
                WatchCustom("CuiNavigationSelectionBrush", _ => UpdateState());
                WatchCustom("CuiNavigationSelectionForegroundBrush", _ => UpdateState());
                Register("AccentRole", typeof(CuiAccentRole), CuiAccentRole.None, value =>
                { _accentRole = (CuiAccentRole)value!; RefreshAccentRole(); RefreshFontRole(); });
                // Generic chromeless/icon appearance: suppresses interaction (hover/pressed) paint
                // while retaining the real selected background and visible keyboard focus. The
                // setter refreshes the CUI interaction state immediately (mirroring the Selected
                // setter) so that flipping the effective/bound value while a pointer is already
                // hovered/pressed applies/clears the interaction paint without waiting for a new
                // native pointer notification.
                Register("Chromeless", typeof(bool), false, value => { _chromeless = value is true; UpdateState(); });
                WatchCustom("CuiButtonRoundnessPercent", value =>
                { _roundnessPercent = value is double percent ? percent : null; RefreshRoundness(); });
                foreach (var tier in new[] { "Primary", "Secondary", "Tertiary", "Text", "Negative" })
                {
                    WatchCustom($"CuiAccent{tier}Brush", _ => RefreshAccentRole());
                    WatchCustom($"CuiAccent{tier}ForegroundBrush", _ => RefreshAccentRole());
                    WatchCustom($"CuiAccent{tier}Background", _ => RefreshAccentRole());
                    WatchCustom($"CuiAccent{tier}HoverBackground", _ => UpdateState());
                    WatchCustom($"CuiAccent{tier}PressedBackground", _ => UpdateState());
                    Watch($"CuiAccent{tier}HoverBrush", null);
                    Watch($"CuiAccent{tier}PressedBrush", null);
                    Watch($"CuiAccent{tier}HoverForegroundBrush", null);
                    Watch($"CuiAccent{tier}PressedForegroundBrush", null);
                }
            }
            Watch("CuiTextBrush", "Foreground");
            if (control is TextBlock text)
                _subscriptions.Add(new CuiButtonContentForeground(text,
                    brush => Set("Foreground", brush, CuiPropertyLevel.Theme, "CUI button content foreground", 1),
                    () => Store.Remove("Foreground", CuiPropertyLevel.Theme, "CUI button content foreground")));
            if (control is Button or MenuItem)
                Watch("CuiButtonVerticalContentAlignment", "VerticalContentAlignment");
            if (control is Button and not (CheckBox or RadioButton or ToggleSwitch))
                Watch("CuiButtonHorizontalContentAlignment", "HorizontalContentAlignment");
            Watch("CuiFlowDirection", "FlowDirection");
            if (control is ContextMenu)
            {
                Watch("CuiPopupHorizontalOffset", "HorizontalOffset");
                Watch("CuiPopupVerticalOffset", "VerticalOffset");
            }
            // Generic selected surfaces and list rows use the theme selection fill/border. MenuItem
            // keeps its authored background and uses the shared derived wash plus focus/selection
            // border cue. Observe selection resources on every control; hover/pressed brushes remain
            // interactive-control-only so quiet containers do not paint unwanted hover islands.
            Watch("CuiSelectionBrush", null); Watch("CuiSelectionForegroundBrush", null); Watch("CuiMenuSelectionBrush", null); Watch("CuiSelectionIndicatorBrush", null);
            if (!interactive) return;
            Set("FocusAdorner", new FuncTemplate<Control>(() =>
            {
                // The backend still creates this visual only for native keyboard
                // Tab/Directional focus and removes it on LostFocus.
                (_focusRing as CuiCommandFocusAdorner)?.Retire();
                if (UsesCommandFocusAdorner && _control is Button button)
                {
                    var command = new CuiCommandFocusAdorner(button);
                    if (_commandFocusFrame is { } weak && weak.TryGetTarget(out var frame))
                        command.BindFrame(frame);
                    _focusRing = command;
                }
                else _focusRing = new Border { IsHitTestVisible = false };
                RefreshFocusRing();
                return _focusRing;
            }), CuiPropertyLevel.BuiltIn, "CUI keyboard focus indicator", 0);
            Watch("CuiControlPadding", "Padding"); Watch("CuiControlMinHeight", "MinHeight");
            Watch("CuiControlRadius", "CornerRadius"); Watch("CuiControlBorderWidth", "BorderWidth");
            if (control is Button and not (CheckBox or RadioButton or ToggleSwitch))
            {
                Watch("CuiButtonBorderWidth", "BorderWidth", "CUI button boundary", 1);
                // Separate the ordinary action geometry from fields/choices and
                // keep authored instance geometry and custom font roles authoritative.
                const string atlasButton = "CUI button metrics";
                Watch("CuiButtonPadding", "Padding", atlasButton, 1);
                Watch("CuiButtonMinHeight", "MinHeight", atlasButton, 1);
                Watch("CuiButtonRadius", "CornerRadius", atlasButton, 1);
                Watch("CuiButtonFontSize", "FontSize", atlasButton, 1);
                Watch("CuiButtonFontWeight", "FontWeight", atlasButton, 1);
            }
            Watch("CuiControlBorderBrush", "BorderColor");
            Watch(control is TextBox or ComboBox or NumericUpDown ? "CuiInputSurfaceBrush" : "CuiButtonBrush", "Background");
            if (control is TextBox or ComboBox or NumericUpDown) Watch("CuiInputRadius", "CornerRadius", "CUI field shape", 1);
            if (control is CheckBox or RadioButton) Watch("CuiChoiceBorderBrush", "BorderColor", "CUI choice boundary", 1);
            if (control is Menu)
            {
                Watch("CuiTransparentBrush", "Background", "CUI menu container", 1);
                Set("BorderWidth", new Thickness(0), CuiPropertyLevel.Theme, "CUI menu container", 1);
                Set("Padding", new Thickness(0), CuiPropertyLevel.Theme, "CUI menu container", 1);
            }
            if (control is MenuItem or ListBoxItem)
            {
                Watch("CuiTransparentBrush", "Background", "CUI menu row", 1);
                Watch("CuiMenuItemBorderWidth", "BorderWidth", "CUI menu row", 1);
                Watch("CuiMenuItemRadius", "CornerRadius", "CUI menu row", 1);
            }
            if (control is MenuItem)
                Watch("CuiMenuItemPadding", "Padding", "CUI menu row", 1);
            // A selectable list row has its own density role. Menu padding is for
            // command rows; applying it to list rows made editor panes sparse.
            if (control is ListBoxItem)
            {
                Watch("CuiListRowPadding", "Padding", "CUI list row", 1);
                Watch("CuiListRowMinHeight", "MinHeight", "CUI list row", 1);
            }
            foreach (var key in new[] { "CuiButtonHoverBrush", "CuiButtonPressedBrush", "CuiButtonHoverForegroundBrush", "CuiButtonPressedForegroundBrush",
                "CuiFocusBrush", "CuiValidationBrush", "CuiDisabledOpacity", "CuiFocusIndicatorThickness" }) Watch(key, null);
            if (control is Button)
            {
                Watch("CuiComicDisabledBrush", null);
                Watch("CuiComicDisabledForegroundBrush", null);
                Watch("CuiDisabledPrimaryBrush", null);
                Watch("CuiDisabledPrimaryForegroundBrush", null);
            }
            if (control is TextBox)
            {
                Watch("CuiTextBrush", "CaretBrush"); Watch("CuiTextSoftBrush", "PlaceholderForeground");
                Watch("CuiTextSelectionBrush", "SelectionBrush");
                Watch("CuiTextSelectionForegroundBrush", "SelectionForegroundBrush");
            }
        }

        public AvaloniaProperty? Property(string name)
        {
            var canonical = Canonical(name);
            if (_mapped.TryGetValue(canonical, out var known)) return known;
            var backend = canonical.ToLowerInvariant() switch
            {
                "border" or "bordercolor" => "BorderBrush", "borderwidth" => "BorderThickness", "checked" => "IsChecked",
                "layer" => "ZIndex", "value" when _control is TextBox => "Text",
                "content" when _control is MenuItem => "Header",
                "defaultaction" when _control is Button => "IsDefault",
                "cancelaction" when _control is Button => "IsCancel", _ => canonical
            };
            var property = AvaloniaPropertyRegistry.Instance.GetRegistered(_control.GetType())
                .Concat(AvaloniaPropertyRegistry.Instance.GetRegisteredDirect(_control.GetType()))
                .FirstOrDefault(candidate => candidate.Name.Equals(backend, StringComparison.OrdinalIgnoreCase));
            if (property is null || property.IsReadOnly) return null;
            _mapped[canonical] = property;
            return property;
        }

        public bool Set(string name, object? value, CuiPropertyLevel level, string source, long order)
        {
            name = Canonical(name);
            if (CuiInterfaceScale.IsAuthored(source))
            {
                if (_interfaceMetrics is null)
                {
                    _interfaceMetrics = new(StringComparer.OrdinalIgnoreCase);
                    WatchCustom(CuiInterfaceScale.ResourceKey, RefreshInterfaceMetrics);
                }
                _interfaceMetrics.Add(name);
            }
            if (_custom.ContainsKey(name)) { Store.Set(name, value, level, source, order); return true; }
            var property = Property(name);
            if (property is null) return false;
            if (!Store.Contains(name))
            {
                object? initial = name.Equals("Opacity", StringComparison.OrdinalIgnoreCase) ? 1d :
                    property.PropertyType.IsValueType ? Activator.CreateInstance(property.PropertyType) : null;
                Store.Register(name, property.PropertyType, initial);
            }
            Store.Set(name, value, level, source, order);
            Apply(Store.Resolve(name));
            return true;
        }
        public void Register(string name, Type valueType, object? builtInDefault, Action<object?> apply)
        {
            name = Canonical(name); ArgumentNullException.ThrowIfNull(apply);
            if (_mapped.ContainsKey(name) || _custom.ContainsKey(name)) throw new InvalidOperationException($"CUI projection '{name}' is already registered.");
            Store.Register(name, valueType, builtInDefault); _custom.Add(name, apply); Apply(Store.Resolve(name));
        }

        public void ConfigurePart(TemplatePart part)
        {
            if (_part == part) return;
            _part = part;
            const string source = "CUI template part";
            void Value(string name,object value) => Set(name,value,CuiPropertyLevel.Theme,source,1);
            if (part != TemplatePart.EmbeddedInput) Value("Padding",new Thickness(0));
            Value("BorderWidth",new Thickness(0));
            Value("MinWidth",0d);Value("MinHeight",0d);
            // Scrollbar/slider rail buttons are compact template parts. Their inherited
            // Button metric watches fire after this configuration and must not restore
            // ordinary button padding or minimum height.
            if (part == TemplatePart.RailButton)
            {
                Set("Padding",new Thickness(0),CuiPropertyLevel.Theme,source,2);
                Set("MinHeight",0d,CuiPropertyLevel.Theme,source,2);
            }
            if (part is TemplatePart.ScrollBar or TemplatePart.RailButton or TemplatePart.DisclosureButton or TemplatePart.SpinnerButton or TemplatePart.EmbeddedInput)
                Watch("CuiTransparentBrush","Background",source,1);
            if (part == TemplatePart.ScrollThumb)
            {
                Watch("CuiScrollThumbBrush","Background",source,1);
                Watch("CuiScrollThumbRadius","CornerRadius",source,1);
                Watch("CuiScrollBarSize","MinWidth",source,1);Watch("CuiScrollBarSize","MinHeight",source,1);
                Watch("CuiScrollThumbHoverBrush",null);Watch("CuiScrollThumbPressedBrush",null);
            }
            if (_control is Thumb thumb)
            {
                void Started(object? sender,Avalonia.Input.VectorEventArgs args) { _dragging=true;UpdateState(); }
                void Completed(object? sender,Avalonia.Input.VectorEventArgs args) { _dragging=false;UpdateState(); }
                thumb.DragStarted+=Started;thumb.DragCompleted+=Completed;
                _subscriptions.Add(new CallbackDisposable(()=> {thumb.DragStarted-=Started;thumb.DragCompleted-=Completed;}));
            }
            if (part == TemplatePart.SpectrumThumb)
            {
                Watch("CuiSliderThumbBrush", "Background", source, 1);
                Watch("CuiSpectrumEdgeBrush", "BorderColor", source, 1);
                Watch("CuiSpectrumEdgeWidth", "BorderWidth", source, 2);
                Watch("CuiSpectrumThumbSize", "Width", source, 1);
                Watch("CuiSpectrumThumbSize", "Height", source, 1);
                Watch("CuiSpectrumThumbRadius", "CornerRadius", source, 1);
            }
            if (part == TemplatePart.SliderThumb)
            {
                Watch("CuiSliderThumbBrush","Background",source,1);
                Watch("CuiSliderThumbEdgeBrush","BorderColor",source,1);
                Value("BorderWidth",new Thickness(2));
                Watch("CuiThumbSize","Width",source,1);Watch("CuiThumbSize","Height",source,1);
                Watch("CuiThumbRadius","CornerRadius",source,1);
            }
            if (part == TemplatePart.SpinnerButton)
            {
                Watch("CuiSpinnerButtonWidth","Width",source,1);Watch("CuiSpinnerButtonHeight","Height",source,1);
            }
            if (part == TemplatePart.FloatingMenuItem)
            {
                Watch("CuiFloatingMenuItemMinHeight", "MinHeight", source, 1);
                Watch("CuiFloatingMenuItemPadding", "Padding", source, 1);
                Watch("CuiMenuLabelWeight", "FontWeight", source, 1);
            }
            if (part == TemplatePart.ScrollBar && _control is ScrollBar bar)
            {
                void Dimensions()
                {
                    if (!_resources.TryGetValue("CuiScrollBarSize",out var size) || size is not double width) return;
                    Value("Width",bar.Orientation == Avalonia.Layout.Orientation.Vertical ? width : double.NaN);
                    Value("Height",bar.Orientation == Avalonia.Layout.Orientation.Horizontal ? width : double.NaN);
                }
                _subscriptions.Add(_control.GetResourceObservable("CuiScrollBarSize").Subscribe(new ResourceObserver(value =>
                { if (value is double) { _resources["CuiScrollBarSize"]=value;Dimensions(); } })));
                bar.PropertyChanged += PartOrientationChanged;
                void PartOrientationChanged(object? sender,AvaloniaPropertyChangedEventArgs change)
                { if (change.Property == ScrollBar.OrientationProperty) Dimensions(); }
                _subscriptions.Add(new CallbackDisposable(()=>bar.PropertyChanged-=PartOrientationChanged));
                Dimensions();
            }
            UpdateState();
        }

        public void AttachOptInHoverSurface()
        {
            if (_control is CuiContainerControl container)
                _optInHoverSurface ??= new CuiHoverFeedback(container, container, Store, "cui-hover-surface");
        }

        private void Watch(string key, string? property, string source = "CUI inherited theme", long order = 0)
        {
            object? previous = null;
            var observed = false;
            _subscriptions.Add(_control.GetResourceObservable(key).Subscribe(new ResourceObserver(value =>
            {
                if (value == AvaloniaProperty.UnsetValue || value is null) return;
                // Resource notifications are dictionary-wide, including ancestor
                // dictionaries shadowed by this control's own palette. Compare
                // per subscription: one key can project to several properties.
                if (observed && Equals(previous, value)) return;
                _resources[key] = value;
                if (property is not null) Set(property, value, CuiPropertyLevel.Theme, source, order);
                UpdateState();
                // Only a completed projection may suppress identical future
                // notifications. A failed observer must be able to retry.
                previous = value;
                observed = true;
            })));
        }

        private void WatchCustom(string key, Action<object?> changed)
        {
            object? previous = AvaloniaProperty.UnsetValue; var observed = false;
            _subscriptions.Add(_control.GetResourceObservable(key).Subscribe(new ResourceObserver(value =>
            {
                if (value == AvaloniaProperty.UnsetValue) value = null;
                if (observed && Equals(previous, value)) return;
                if (value is null) _resources.Remove(key); else _resources[key] = value;
                changed(value); previous = value; observed = true;
            })));
        }

        private void RefreshFontRole()
        {
            const string source = "CUI semantic font role";
            var role = _fontRole == CuiFontRole.Main ? _accentRole switch
            {
                CuiAccentRole.Primary or CuiAccentRole.Negative => CuiFontRole.PrimaryButton,
                CuiAccentRole.Secondary => CuiFontRole.SecondaryButton,
                CuiAccentRole.Tertiary => CuiFontRole.TertiaryButton,
                _ => _fontRole
            } : _fontRole;
            if (!Enum.IsDefined(role)) throw new ArgumentOutOfRangeException(nameof(role));
            var families = _resources.GetValueOrDefault("CuiRoleFontFamilies") as CuiRoleFontFamilies;
            var selected = role switch
            {
                CuiFontRole.PageTitle or CuiFontRole.SectionTitle or CuiFontRole.DialogHeading or CuiFontRole.Heading
                    => families?.Heading,
                CuiFontRole.Code => families?.Code,
                _ when families?.BodyOverride == true => families.Body,
                _ => null
            };
            if (_customFonts is null)
            {
                Store.RemoveSource(CuiPropertyLevel.Theme, source);
                if (selected is not null) Set("FontFamily", selected, CuiPropertyLevel.Theme, source, 2);
                // Atlas v5.2 owner density: the shared shell carries the
                // semantic weight for page, section, navigation, field and
                // dialog roles. It sits at theme level (priority 2) so a
                // deliberate authored instance weight still wins, and it is
                // absent outside the Atlas-matched appearance.
                if (CuiAtlasDensityRoles.WeightedRoles.Contains(role) &&
                    _resources.TryGetValue(CuiAtlasDensityRoles.ResourceKey(role), out var densityWeight) &&
                    densityWeight is FontWeight roleWeight)
                    Set("FontWeight", roleWeight, CuiPropertyLevel.Theme, source, 2);
                return;
            }
            var font = role switch
            {
                CuiFontRole.PrimaryButton => _customFonts.PrimaryButton,
                CuiFontRole.SecondaryButton => _customFonts.SecondaryButton,
                CuiFontRole.TertiaryButton => _customFonts.TertiaryButton,
                CuiFontRole.Heading => _customFonts.Heading, CuiFontRole.Body => _customFonts.Body,
                CuiFontRole.Code => _customFonts.Code,
                // These Atlas roles name a title, label or navigation surface;
                // a custom theme keeps its own heading, body and main typography
                // for them rather than inventing new user settings.
                CuiFontRole.PageTitle or CuiFontRole.SectionTitle or CuiFontRole.DialogHeading => _customFonts.Heading,
                CuiFontRole.SectionLabel or CuiFontRole.FieldLabel => _customFonts.Body,
                _ => _customFonts.Main
            };
            Set("FontFamily", selected ?? new FontFamily(CuiCustomThemeFonts.ResourceFamily(font.Family)), CuiPropertyLevel.Theme, source, 2);
            Set("FontWeight", (FontWeight)font.Weight, CuiPropertyLevel.Theme, source, 2);
            Set("FontSize", font.Size * _customFontScale, CuiPropertyLevel.Theme, source, 2);
        }

        private void RefreshAccentRole()
        {
            const string source = "CUI semantic accent role";
            if (!Enum.IsDefined(_accentRole)) throw new ArgumentOutOfRangeException(nameof(_accentRole));
            if (_accentRole == CuiAccentRole.None) Store.RemoveSource(CuiPropertyLevel.Theme, source);
            else
            {
                if (_resources.TryGetValue($"CuiAccent{_accentRole}Background", out var brush) ||
                    _resources.TryGetValue($"CuiAccent{_accentRole}Brush", out brush))
                    Set("Background", brush, CuiPropertyLevel.Theme, source, 2);
                if (_resources.TryGetValue($"CuiAccent{_accentRole}ForegroundBrush", out var foreground))
                    Set("Foreground", foreground, CuiPropertyLevel.Theme, source, 2);
                else Store.Remove("Foreground", CuiPropertyLevel.Theme, source);
            }
            UpdateState();
        }

        private void RefreshRoundness()
        {
            const string source = "CUI button roundness";
            if (_roundnessPercent is not { } percent) { Store.RemoveSource(CuiPropertyLevel.Theme, source); return; }
            var side = Math.Min(_control.Bounds.Width, _control.Bounds.Height);
            if (side > 0) Set("CornerRadius", new CornerRadius(side * .5 * percent / 100), CuiPropertyLevel.Theme, source, 2);
        }

        private void NativeChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
        {
            if (_applying) return;
            if (change.Property == Visual.BoundsProperty && _control is Button) RefreshRoundness();
            var mapped = _mapped.FirstOrDefault(pair => pair.Value == change.Property);
            // Editable native input owns its in-progress representation (including
            // invalid text); the CUI writeback/validation contract owns commit.
            var inputRepresentation = IsInputRepresentation(change.Property);
            if (!inputRepresentation && mapped.Key is not null && Store.Contains(mapped.Key)) Apply(Store.Resolve(mapped.Key));
            if (change.Property.Name is "IsPointerOver" or "IsPressed" or "IsChecked" or "IsSelected" or "IsEnabled" or "IsEffectivelyEnabled" or "IsKeyboardFocusWithin" or "HasError")
                UpdateState();
        }

        private string AccentStateBackground(string state) =>
            _resources.ContainsKey($"CuiAccent{_accentRole}{state}Background")
                ? $"CuiAccent{_accentRole}{state}Background" : $"CuiAccent{_accentRole}{state}Brush";

        private string AccentStateForeground(string state) =>
            _resources.ContainsKey($"CuiAccent{_accentRole}{state}ForegroundBrush")
                ? $"CuiAccent{_accentRole}{state}ForegroundBrush" : $"CuiAccent{_accentRole}ForegroundBrush";

        private void UpdateState()
        {
            if (!_compoundFocus && _focusRing is not CuiCommandFocusAdorner) RefreshFocusRing();
            // This is CUI's built-in state Style. Authored overlays use their own
            // source order, so they are not overridden by a donor selector.
            const string source = "CUI interaction state";
            var desired = new Dictionary<string, object?>();
            void State(string name, string key)
            { if (_resources.TryGetValue(key, out var value)) desired[name] = value; }
            var professional = _resources.GetValueOrDefault("CuiTheme") is CuiTheme.Professional &&
                _resources.GetValueOrDefault("CuiHighContrast") is not true;
            var rail = _control is Menu || _part is TemplatePart.RailButton or TemplatePart.ScrollBar or TemplatePart.EmbeddedInput;
            if (_part == TemplatePart.ScrollThumb)
            {
                if (_dragging) State("Background","CuiScrollThumbPressedBrush");
            }
            if (_selected || _control is ToggleButton { IsChecked: true } or ListBoxItem { IsSelected: true } or MenuItem { IsSelected: true })
            {
                // MenuItem selection is an interaction cue, not ownership of its authored fill.
                // Its border indicator and hover outline remain visible without replacing an
                // authored/app background or foreground. Other selected controls keep their
                // existing selection surface contract.
                if (_control is Button && _accentRole == CuiAccentRole.Primary)
                {
                    State("Background", AccentStateBackground(string.Empty));
                    State("Foreground", AccentStateForeground(string.Empty));
                }
                else if (_control is Button && _selectionRole == CuiSelectionRole.Navigation &&
                         _resources.ContainsKey("CuiNavigationSelectionBrush"))
                {
                    State("Background", "CuiNavigationSelectionBrush");
                    State("Foreground", "CuiNavigationSelectionForegroundBrush");
                }
                else if (_control is not MenuItem && (_control is not ComboBoxItem ||
                    _resources.GetValueOrDefault("CuiHighContrast") is true))
                {
                    State("Background", _control is ListBoxItem ? "CuiMenuSelectionBrush" : "CuiSelectionBrush");
                    // The selection fill can be dark (e.g. Bubble Light AccentSoft);
                    // pair it with the contrast-ensured selection ink, not plain text.
                    if (_control is Button)
                        State("Foreground", "CuiSelectionForegroundBrush");
                }
                if (!_compoundFocus)
                {
                    State("BorderColor", "CuiSelectionIndicatorBrush");
                    // In borderless themes (e.g. Professional where CuiButtonBorderWidth is 0),
                    // a selected non-primary Button needs a visible indicator outline so selected
                    // option pills (e.g. Keep Models Loaded, List/Grid) are unmistakably distinct.
                    if (!professional && _control is Button && _accentRole == CuiAccentRole.None && _selectionRole == CuiSelectionRole.Default &&
                        _resources.TryGetValue("CuiButtonBorderWidth", out var bw) && bw is Thickness thickness &&
                        thickness == default)
                        desired["BorderWidth"] = new Thickness(1.5);
                }
            }
            if (professional && !rail && !_compoundFocus && !_chromeless && _control is Button { IsEffectivelyEnabled: true }
                && _accentRole != CuiAccentRole.None)
            {
                desired["BorderWidth"] = default(Thickness);
            }
            if (!rail && !_compoundFocus && !_chromeless && _control is Button { IsPressed: true })
            { State("Background", _accentRole == CuiAccentRole.None ? "CuiButtonPressedBrush" : AccentStateBackground("Pressed")); State("Foreground", _accentRole == CuiAccentRole.None ? "CuiButtonPressedForegroundBrush" : AccentStateForeground("Pressed")); }
            if (!_compoundFocus && _control.IsKeyboardFocusWithin)
            {
                State("BorderColor", "CuiFocusBrush");
            }
            if (CuiInputValidationProperties.GetHasError(_control)) State("BorderColor", "CuiValidationBrush");
            if (!_control.IsEffectivelyEnabled)
            {
                if (!rail && !_chromeless && _control is Button && _accentRole == CuiAccentRole.Primary &&
                    _resources.GetValueOrDefault("CuiComicDisabledBrush") is IBrush)
                {
                    State("Background", "CuiComicDisabledBrush");
                    State("Foreground", "CuiComicDisabledForegroundBrush");
                }
                else if (!rail && !_chromeless && _control is Button && _accentRole == CuiAccentRole.Primary &&
                    _resources.GetValueOrDefault("CuiDisabledPrimaryBrush") is IBrush)
                {
                    State("Background", "CuiDisabledPrimaryBrush");
                    State("Foreground", "CuiDisabledPrimaryForegroundBrush");
                }
                else State("Opacity", "CuiDisabledOpacity");
            }
            // Reconcile each final value once. Removing and reapplying an
            // unchanged hover/focus state exposes the base style and invalidates
            // layout/rendering for every unrelated palette notification.
            foreach (var name in new[] { "Background", "Foreground", "BorderColor", "BorderWidth", "Opacity" })
                if (desired.TryGetValue(name, out var value)) Set(name, value, CuiPropertyLevel.Overlay, source, -100);
                else Store.Remove(name, CuiPropertyLevel.Overlay, source);

            // The focus-only paint must follow the final winning interaction
            // appearance, not the selection/hover fill from the previous state.
            if (!_compoundFocus && _focusRing is CuiCommandFocusAdorner) RefreshFocusRing();
        }

        private void RefreshFocusRing()
        {
            if (_focusRing is null) return;
            // The native adorner layer draws focus without changing control
            // measurements, so keyboard and pointer focus cannot move targets.
            var preferred = _resources.GetValueOrDefault("CuiFocusBrush") as IBrush;
            var thickness = _resources.GetValueOrDefault("CuiFocusIndicatorThickness") is double width ? width : 2;
            if (_focusRing is CuiCommandFocusAdorner command)
            {
                command.Configure(preferred, thickness, UsesCommandFocusAdorner);
                return;
            }
            _focusRing.BorderBrush = preferred;
            _focusRing.BorderThickness = new Thickness(thickness);
            if (_control is TemplatedControl templated) _focusRing.CornerRadius = templated.CornerRadius;
        }

        private bool _innerColumn;
        private double _columnWidth = double.PositiveInfinity;

        // Page padding and width belong to the content inside the viewport.
        // Keep the scrollbar at the edge even as the column width changes.
        public void UpdateContentColumn()
        {
            if (_control is not CuiContainerControl column) return;
            var inner = _followWidth && column.IsVerticalViewport;
            if (_innerColumn == inner) return;
            _innerColumn = inner;
            if (!inner)
            {
                column.Layout.MaxWidth = double.PositiveInfinity;
                column.Layout.Margin = default;
            }
            if (Store.Contains("MaxWidth")) Apply(Store.Resolve("MaxWidth"));
            if (Store.Contains("Padding")) Apply(Store.Resolve("Padding"));
        }

        private void UpdateColumnWidth(object? value)
        {
            var factor = _followWidth && value is CuiContentWidth { ColumnFactor: >= .5 and <= 2 } width
                ? width.ColumnFactor : 1d;
            if (_columnFactor == factor) return;
            _columnFactor = factor;
            if (Store.Contains("MaxWidth")) Apply(Store.Resolve("MaxWidth"));
        }

        private void RefreshInterfaceMetrics(object? value)
        {
            var scale = CuiInterfaceScale.ValidScale(value);
            if (_interfaceScale == scale) return;
            _interfaceScale = scale;
            if (_interfaceMetrics is null) return;
            foreach (var name in _interfaceMetrics)
                if (Store.Contains(name) && Store.Resolve(name) is { } metric && CuiInterfaceScale.IsAuthored(metric.Source))
                    Apply(metric);
        }

        private void Apply(CuiEffectiveProperty resolved)
        {
            var value = CuiInterfaceScale.IsAuthored(resolved.Source)
                ? CuiInterfaceScale.Apply(resolved.Value, _interfaceScale) : resolved.Value;
            // Recompute from the winning unscaled value on both changes. The
            // preference is scoped to authored content columns, never modals.
            if (_columnFactor != 1 && value is double maximum &&
                resolved.Name.Equals("MaxWidth", StringComparison.OrdinalIgnoreCase))
                value = maximum * _columnFactor;
            if (_innerColumn && _control is CuiContainerControl column)
            {
                if (resolved.Name == "MaxWidth" && value is double limit)
                {
                    _columnWidth = limit;
                    value = double.PositiveInfinity;
                }
                if (resolved.Name == "Padding" && value is Thickness padding)
                {
                    column.Layout.Margin = padding;
                    value = default(Thickness);
                }
                if (resolved.Name is "MaxWidth" or "Padding")
                    column.Layout.MaxWidth = Math.Max(0, _columnWidth - column.Layout.Margin.Left - column.Layout.Margin.Right);
            }
            if (_control is Button and not (CheckBox or RadioButton or ToggleSwitch) &&
                resolved.Name == "MinHeight" && resolved.Level == CuiPropertyLevel.Theme && value is double floor)
            {
                var height = double.IsFinite(_control.Height) ? _control.Height : double.PositiveInfinity;
                value = Math.Min(floor, Math.Min(height, _control.MaxHeight));
            }
            if (_custom.TryGetValue(resolved.Name, out var apply)) { apply(value); return; }
            if (!_mapped.TryGetValue(resolved.Name, out var property) || Equals(_control.GetValue(property), value)) return;
            _applying = true;
            try
            {
                // Native priority is only the final renderer transport. It never
                // selects a CUI winner. Editable input representations stay local.
                // Range endpoints participate in native coercion together. The
                // pinned backend's animated/base-value coercion can restore its
                // default endpoint when the other endpoint changes. Transport
                // this input configuration at local priority, retaining the CUI
                // store and NativeChanged fence as its sole value authority.
                var rangeEndpoint = _control is RangeBase && property.Name is "Minimum" or "Maximum";
                var priority=property.IsDirect||IsInputRepresentation(property)||rangeEndpoint?BindingPriority.LocalValue:BindingPriority.Animation;
                var fence=_control.SetValue(property,value,priority);
                if(fence is not null)
                {
                    // Set the replacement fence before disposing the previous one:
                    // disposing first exposes a transient default (null) effective
                    // value, which template bindings publish and can complete from,
                    // leaving e.g. a button frame permanently background-less and
                    // therefore unhit-testable in the centre after hover/press.
                    if(_nativeFences.TryGetValue(property,out var previous))previous.Dispose();
                    _nativeFences[property]=fence;
                }
            }
            finally { _applying = false; }
            if (property.Name is "Height" or "MaxHeight" && _control is Button && Store.Contains("MinHeight"))
                Apply(Store.Resolve("MinHeight"));
            // The backend raises its effective input-state notification inside
            // SetValue. That notification is intentionally ignored by the native
            // appearance fence above; refresh the CUI state once projection has
            // finished so releasing a busy/owner gate removes disabled styling.
            if (property.Name is "IsEnabled" or "IsChecked" or "IsSelected") UpdateState();
        }
        private bool IsInputRepresentation(AvaloniaProperty property) =>
            _control is TextBox && property.Name=="Text" || _control is ToggleButton or MenuItem && property.Name=="IsChecked" ||
            _control is RangeBase or NumericUpDown && property.Name=="Value" ||
            _control is SelectingItemsControl && property.Name is "SelectedIndex" or "SelectedItem";
        public void Dispose()
        {
            (_focusRing as CuiCommandFocusAdorner)?.Retire();
            _commandFocusFrame = null;
            _optInHoverSurface?.Dispose();
            _focusRequest?.Dispose();
            _control.PropertyChanged-=NativeChanged;foreach(var subscription in _subscriptions)subscription.Dispose();_subscriptions.Clear();
            foreach(var fence in _nativeFences.Values)fence.Dispose();_nativeFences.Clear();
        }
    }

    private sealed class CallbackDisposable(Action cleanup) : IDisposable
    { public void Dispose() => cleanup(); }

    private sealed class ResourceObserver(Action<object?> next) : IObserver<object?>
    { public void OnNext(object? value) => next(value); public void OnCompleted() { } public void OnError(Exception error) => throw error; }
}
