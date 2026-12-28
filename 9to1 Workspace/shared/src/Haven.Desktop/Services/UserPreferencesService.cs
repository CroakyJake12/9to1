/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Desktop/UserPreferencesService.cs, in the Desktop composition layer, which starts and wires the Avalonia application.
 * What: This file owns HavenThemePreset, HavenPreferenceSnapshot, UserPreferencesService, Preferences. Read the type and member comments below as a map of each responsibility.
 * How: Public members form the callable contract; private members hold implementation details; asynchronous members carry cancellation through I/O.
 * Why: The file keeps one cohesive responsibility in a predictable location so callers can find and replace it without unrelated changes.
 * Maintenance: Preserve the layer boundary, nullability annotations, cancellation flow, and existing public signatures when changing this file.
 */

using System.Text.Json;
using System.Text.Json.Nodes;
using HavenOS.Home.Core;
using Avalonia;
using Avalonia.Media;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Avalonia.Styling;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Controls;
using Haven.Desktop.HavenUI.Tokens;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Shell;
namespace Haven.Desktop;

/// <summary>
/// Represents haven theme preset and keeps its related state and behavior together.
/// </summary>
public sealed record HavenThemePreset(
    string Id,
    string Name,
    string Description,
    string Background,
    string Panel,
    string Panel2,
    string Text,
    string Muted,
    string Accent,
    string Blue,
    bool Light,
    string NubColor = "#00000000",
    bool CardBorder = false);

/// <summary>
/// Represents haven preference snapshot and keeps its related state and behavior together.
/// </summary>
public sealed record HavenPreferenceSnapshot(
    bool AutoSwitchCompatibleModels,
    bool ShowAgenticInChat,
    bool VerticalTabs,
    bool ConfidenceMeter,
    bool AutoCompactContext,
    int CompactAtPercent,
    bool AdaptiveHelp,
    bool BrowserSideAssistant,
    bool AutoWakeOllama,
    double Temperature,
    int ContextLimit,
    int ActionLimit,
    PermissionMode FilePermission,
    PermissionMode CommandPermission,
    PermissionMode BrowserPermission,
    PermissionMode ComputerPermission);

/// <summary>How a Space submits follow-up work while a task is active.</summary>
public enum SpaceSubmitMode
{
    Steer = 1,
    Queue = 2
}

/// <summary>
/// Represents user preferences service and keeps its related state and behavior together.
/// </summary>
public sealed partial class UserPreferencesService
{
    /// <summary>
    /// Stores json options locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    /// <summary>
    /// Stores path locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private readonly string _path;
    /// <summary>
    /// Stores preferences locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private Preferences _preferences;
    private JsonObject _preferenceBaseline = new();
    private HavenUiAppearance? _homeAppearancePresentation;
    private CuiTheme? _homeThemePresentation;
    private CuiAccentPreference? _homeAccentPresentation;
    private CuiAccessibilitySettings? _homeAccessibilityPresentation;
    private CuiCustomTheme? _homeCustomThemePresentation;

    /// <summary>Typed recovery state for corrupt, unreadable or incompatible preference data.</summary>
    public UserPreferenceRecoveryState RecoveryState { get; private set; } = UserPreferenceRecoveryState.None;

    /// <summary>Diagnostic message describing preference recovery, when recovery occurred.</summary>
    public string? Diagnostic { get; private set; }

    /// <summary>
    /// Stores legacy theme ids locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private static readonly HashSet<string> LegacyThemeIds = new(StringComparer.OrdinalIgnoreCase) { "midnight", "graphite", "ocean", "forest" };

    public UserPreferencesService(IAppPaths paths)
    {
        _path = Path.Combine(paths.DataDirectory, "preferences.json");
        var loadFailed = false;
        try
        {
            _preferences = Load();
            const int currentAppearanceVersion = 2;
            if (_preferences.HavenUiAppearanceVersion > currentAppearanceVersion || !Enum.IsDefined(_preferences.HavenUiAppearance))
                throw new NotSupportedException("The saved native appearance version is unsupported; preferences were preserved.");
            var migrated = _preferences.HavenUiAppearanceVersion < currentAppearanceVersion;
            if (migrated)
            {
                var previousTheme = _preferences.HavenUiAppearanceVersion == 0 &&
                    !_preferenceBaseline.ContainsKey("havenUiAppearance") &&
                    _preferenceBaseline.ContainsKey("themeId")
                    ? BuiltInThemes.FirstOrDefault(item =>
                        item.Id.Equals(_preferences.ThemeId, StringComparison.OrdinalIgnoreCase))
                    : null;
                _preferences = _preferences with
                {
                    HavenUiAppearance = previousTheme is not null
                        ? previousTheme.Light ? HavenUiAppearance.Bright : HavenUiAppearance.SuperDark
                        : _preferences.HavenUiAppearance,
                    HavenUiAppearanceVersion = currentAppearanceVersion,
                    ThemeId = "haven-ui"
                };
            }
            else if (LegacyThemeIds.Contains(_preferences.ThemeId))
            {
                _preferences = _preferences with { ThemeId = "haven-ui" };
            }

            ApplyCore(_preferences.HavenUiAppearance, save: migrated);
            return;
        }
        catch (Exception error) when (error is InvalidDataException or System.Text.Json.JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Corrupt, unreadable or incompatible preference data must not abort startup.
            // Preserve the durable file bytes and expose a typed diagnostic/recovery state.
            loadFailed = true;
            _preferences = Preferences.Default;
            _preferenceBaseline = new JsonObject();
            Diagnostic = error.Message;
            RecoveryState = error switch
            {
                InvalidDataException => UserPreferenceRecoveryState.Corrupt,
                System.Text.Json.JsonException => UserPreferenceRecoveryState.Corrupt,
                IOException => UserPreferenceRecoveryState.Unreadable,
                UnauthorizedAccessException => UserPreferenceRecoveryState.Unreadable,
                NotSupportedException => UserPreferenceRecoveryState.Incompatible,
                _ => UserPreferenceRecoveryState.Corrupt
            };
        }

        if (loadFailed)
        {
            _preferenceBaseline = new JsonObject();
            _preferences = Preferences.Default;
            ApplyCore(_preferences.HavenUiAppearance, save: false);
        }
    }

    /// <summary>Raised after the canonical HavenUI colour appearance changes.</summary>
    public event EventHandler? AppearanceChanged;

    /// <summary>
    /// Applies one of the four canonical HavenUI colour appearances. Geometry,
    /// typography and navigation remain unchanged.
    /// </summary>
    public void ApplyAppearance(HavenUiAppearance appearance, bool save = true)
    {
        if (!Enum.IsDefined(appearance))
            throw new ArgumentOutOfRangeException(nameof(appearance), appearance, "Unknown CUI appearance.");

        // An explicit legacy appearance choice becomes the active process preference
        // until the authoritative native Home context publishes its next observation.
        _homeAppearancePresentation = null;
        _homeThemePresentation = null;
        _homeCustomThemePresentation = null;
        _homeAccentPresentation = null;
        _preferences = _preferences with
        {
            HavenUiAppearance = appearance,
            HavenUiAppearanceVersion = 2,
            ThemeId = "haven-ui"
        };

        if (save) Save(writeAppearance: true);
        ApplyCore(appearance, save: false);
    }

    /// <summary>
    /// Selects one of the five canonical themes. Layout and navigation are
    /// unchanged; only the theme's visual expression is applied live.
    /// </summary>
    public void ApplyThemeChoice(string? themeName, bool save = true)
    {
        // CUI owns the theme catalogue (owner directive 2026-10-14: merge HUI into CUI, spec
        // takes precedence). CUI-PREF-201 requires Professional, Glow, Playful, Frosted
        // Glass, Bubble, Metallic, Retro and Western plus Create Theme, with Professional as
        // the default, and requires previously saved identities - including Cinematic - to
        // keep working.
        //
        // The previous path resolved through HavenThemeCatalog, which only knew the older
        // five-theme set and fell back to Glow. That both hid four specification themes and
        // made an unknown saved value resolve to a loud identity instead of Professional.
        // CuiThemeCatalog.Parse falls back to Professional and accepts every legacy name.
        var theme = CuiThemeCatalog.Parse(themeName);
        // A theme change is independent from the native Home appearance/accent settings.
        // Retain those authoritative observations while replacing only the selected theme;
        // clearing them would make the presentation fall back to stale legacy preferences.
        _homeThemePresentation = null;
        _homeCustomThemePresentation = null;

        _preferences = _preferences with { HavenUiThemeName = CuiThemeCatalog.Name(theme) };
        // Publication (including CUI active theme) happens only after successful persistence
        // inside ApplyCore; a failed save cannot leave live presentation uncommitted.
        ApplyCore(_preferences.HavenUiAppearance, save);
    }

    /// <summary>
    /// Maps the authoritative CUI theme onto the legacy HavenUI enum still consumed by the
    /// pre-merge palette pipeline.
    ///
    /// This is a temporary seam for merge stage M2. <c>HavenUiTheme</c> is numerically
    /// <c>CuiTheme</c> 0-4, so the five legacy identities map exactly. The four themes that
    /// exist only in CUI (Professional, Frosted Glass, Metallic, Western) have no legacy
    /// counterpart and cannot be expressed by the old pipeline at all, so they render through
    /// the legacy Glow identity transform while CUI owns the neutral surfaces they need.
    /// Removing this seam is stage M2.
    /// </summary>
    internal static HavenUiTheme LegacyThemeFor(CuiTheme theme) => theme switch
    {
        CuiTheme.Glow => HavenUiTheme.Glow,
        CuiTheme.Bubble => HavenUiTheme.Bubble,
        CuiTheme.Retro => HavenUiTheme.Retro,
        CuiTheme.Playful => HavenUiTheme.Playful,
        CuiTheme.Cinematic => HavenUiTheme.Cinematic,
        _ => HavenUiTheme.Glow
    };

    /// <summary>
    /// Enables or disables global accent override with an optional semantic
    /// palette name. An unknown palette name disables the override safely.
    /// </summary>
    public void ApplyAccentOverride(bool enabled, string? paletteName, bool save = true)
    {
        _homeAccentPresentation = null;
        var parsed = AccentColourCatalog.Parse(paletteName);
        _preferences = _preferences with
        {
            OverrideAccentColour = enabled && parsed is not null,
            AccentColourName = parsed is null ? null : AccentColourCatalog.Name(parsed.Value)
        };

        if (save) Save(writeAccent: true);
        ApplyCore(_preferences.HavenUiAppearance, save: false);
    }

    /// <summary>Selects the global UI font family; null or Montserrat restores the bundled default.</summary>
    public void SetFontPreference(string? familyName, bool save = true)
    {
        var name = string.IsNullOrWhiteSpace(familyName) ? null : familyName.Trim();
        if (name is not null && name.Equals(HavenUiFont.DefaultFamily, StringComparison.OrdinalIgnoreCase)) name = null;
        _preferences = _preferences with { FontFamilyName = name };
        ApplyCore(_preferences.HavenUiAppearance, save);
    }

    /// <summary>Toggles the independent user profile-picture preference. Requires a stored asset to enable.</summary>
    public void SetUserAvatarEnabled(bool enabled, bool save = true)
    {
        _preferences = _preferences with { UserAvatarEnabled = enabled && (AvatarStore.Current?.Has(HavenAvatarKind.User) ?? false) };
        ApplyCore(_preferences.HavenUiAppearance, save);
    }

    /// <summary>Toggles the independent Haven profile-picture preference. Requires a stored asset to enable.</summary>
    public void SetHavenAvatarEnabled(bool enabled, bool save = true)
    {
        _preferences = _preferences with { HavenAvatarEnabled = enabled && (AvatarStore.Current?.Has(HavenAvatarKind.Haven) ?? false) };
        ApplyCore(_preferences.HavenUiAppearance, save);
    }

    private void ApplyCore(HavenUiAppearance appearance, bool save)
    {
        // Persist first so a failed save cannot leave already-published global
        // palette/resource state claiming an uncommitted preference.
        if (save) Save();

        // A native Home observation remains the active presentation for unrelated
        // preference writes. Explicit legacy appearance/theme choices clear these
        // caches before entering ApplyCore.
        var activeTheme = _homeThemePresentation ?? CuiThemeCatalog.Parse(_preferences.HavenUiThemeName);
        var activeAppearance = _homeAppearancePresentation ?? appearance;
        var activeAccent = _homeAccentPresentation;
        var cuiAppearance = (CuiAppearance)activeAppearance;
        CuiSurfacePaletteCatalog.ActiveTheme = activeTheme;
        var parsedAccent = activeAccent is null
            ? AccentColourCatalog.Parse(_preferences.AccentColourName)
            : ResolveLegacyAccent(activeAccent);
        var useLegacyAccent = activeAccent is null
            ? _preferences.OverrideAccentColour && parsedAccent is not null
            : activeAccent.Mode == CuiAccentOverrideMode.AllApps && parsedAccent is not null;
        CuiSurfacePaletteCatalog.OverrideAccent = useLegacyAccent;
        CuiSurfacePaletteCatalog.AccentOverride = useLegacyAccent ? (CuiAccentColour)(int)parsedAccent!.Value : null;

        // Publish personalisation into the shared state consulted by every
        // palette resolution (surfaces, tidal background, generated UI).
        HavenPersonalisation.Theme = LegacyThemeFor(activeTheme);
        HavenPersonalisation.OverrideAccent = CuiSurfacePaletteCatalog.OverrideAccent;
        HavenPersonalisation.Accent = parsedAccent;
        HavenPersonalisation.FontFamilyName = _preferences.FontFamilyName;
        HavenUiFont.SetUserFamily(_preferences.FontFamilyName);
        HavenPersonalisation.UserAvatarEnabled = _preferences.UserAvatarEnabled;
        HavenPersonalisation.HavenAvatarEnabled = _preferences.HavenAvatarEnabled;

        var application = Avalonia.Application.Current;
        if (application is not null)
        {
            application.Resources["HavenUiAppearance"] = activeAppearance;
            application.Resources["HavenUiTheme"] = HavenThemeCatalog.Name(LegacyThemeFor(activeTheme));
            application.Resources["HavenFontFamily"] = HavenUiFont.Resolve(HavenUiFont.DefaultFamily);
            // The HUI applier owns the pre-merge palette aliases. Apply it first;
            // the completed CUI palette then republishes its canonical legacy aliases
            // so the HUI pass cannot mutate CuiBackgroundBrush through shared brushes.
            HavenUiResourceApplier.Apply(SurfacePaletteCatalog.For(HavenSurface.Home, activeAppearance));
            try { AppearanceChanged?.Invoke(this, EventArgs.Empty); }
            finally
            {
                // AppearanceChanged may refresh a surface-specific TidalBackground,
                // whose legacy palette aliases share the app CUI brushes. Republish the
                // canonical Home palette last so that callback cannot overwrite it.
                // Until Home supplies an authoritative snapshot, publish the
                // saved legacy font into the same CUI settings consumed by
                // scoped chrome. Preserve all other live accessibility values.
                var accessibility = _homeAccessibilityPresentation
                    ?? (CuiThemeResourceApplier.PublishedAccessibility with { InterfaceFontFamilyOverride = _preferences.FontFamilyName });
                CuiThemeScopeApplier.ApplyGlobalTheme(activeTheme, accessibility: accessibility,
                    appearanceOverride: cuiAppearance, accentPreference: activeAccent, customTheme: _homeCustomThemePresentation);
                application.RequestedThemeVariant = cuiAppearance is CuiAppearance.Dark or CuiAppearance.SuperDark
                    ? ThemeVariant.Dark
                    : ThemeVariant.Light;
            }
        }
        else AppearanceChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Publishes an already-authorised native Home theme observation to process presentation.
    /// This changes no saved UserPreferences bytes; the current Home owner remains authoritative.</summary>
    internal void ApplyHomeThemePresentation(CuiThemeResolution current)
    {
        ArgumentNullException.ThrowIfNull(current);
        var effectiveAppearance = current.Appearance ?? CuiThemeScopeApplier.DetectAppearance();
        var legacyAccent = ResolveLegacyAccent(current.EffectiveAccent);
        _homeAppearancePresentation = (HavenUiAppearance)effectiveAppearance;
        _homeThemePresentation = current.Theme.BaseTheme;
        _homeAccentPresentation = current.EffectiveAccent;
        _homeAccessibilityPresentation = current.Accessibility;
        _homeCustomThemePresentation = current.Theme.CustomTheme;

        CuiSurfacePaletteCatalog.ActiveTheme = current.Theme.BaseTheme;
        CuiSurfacePaletteCatalog.OverrideAccent = current.EffectiveAccent.Mode == CuiAccentOverrideMode.AllApps && legacyAccent is not null;
        CuiSurfacePaletteCatalog.AccentOverride = CuiSurfacePaletteCatalog.OverrideAccent
            ? (CuiAccentColour)(int)legacyAccent!.Value
            : null;
        HavenPersonalisation.Theme = LegacyThemeFor(current.Theme.BaseTheme);
        HavenPersonalisation.OverrideAccent = CuiSurfacePaletteCatalog.OverrideAccent;
        HavenPersonalisation.Accent = legacyAccent;
        HavenPersonalisation.FontFamilyName = current.Accessibility.InterfaceFontFamilyOverride;
        HavenUiFont.SetUserFamily(current.Accessibility.InterfaceFontFamilyOverride);

        if (Avalonia.Application.Current is { } application)
        {
            application.Resources["HavenUiAppearance"] = (HavenUiAppearance)effectiveAppearance;
            application.Resources["HavenUiTheme"] = HavenThemeCatalog.Name(HavenPersonalisation.Theme);
            application.Resources["HavenFontFamily"] = HavenUiFont.Resolve(HavenUiFont.DefaultFamily);
            HavenUiResourceApplier.Apply(SurfacePaletteCatalog.For(HavenSurface.Home, (HavenUiAppearance)effectiveAppearance));
        }
        try { AppearanceChanged?.Invoke(this, EventArgs.Empty); }
        finally
        {
            // The legacy event may refresh the actual surface backdrop and mutate shared
            // alias brushes. The Home owner publishes its full CUI snapshot after it.
            CuiThemeScopeApplier.ApplyGlobalTheme(current.Theme.BaseTheme,
                accessibility: current.Accessibility,
                appearanceOverride: current.Appearance,
                accentPreference: current.EffectiveAccent,
                customTheme: current.Theme.CustomTheme);
            if (Avalonia.Application.Current is { } themedApplication)
                themedApplication.RequestedThemeVariant = CuiSceneVisualResources.Variant(effectiveAppearance);
        }
    }

    private static HavenAccentColour? ResolveLegacyAccent(CuiAccentPreference preference)
    {
        if (preference.Mode != CuiAccentOverrideMode.AllApps || preference.AllAppsColour is not { } colour) return null;
        var selected = Color.Parse(colour);
        foreach (var mode in Enum.GetValues<CuiAppearance>())
        foreach (var candidate in CuiAccentCatalog.Colours)
        {
            var anchor = CuiAccentCatalog.Resolve(candidate, mode).Primary;
            if (selected.R == anchor.R && selected.G == anchor.G && selected.B == anchor.B)
                return AccentColourCatalog.Parse(CuiAccentCatalog.Name(candidate));
        }
        return null;
    }

    /// <summary>
    /// Gets or updates built in themes, the bindable or domain state represented by this property.
    /// </summary>
    private static IReadOnlyList<HavenThemePreset> BuiltInThemes { get; } =
    [
        new("system", "System", "Follows your OS theme and accent color",
            "#202020", "#242424", "#2D2D2D", "#FFFFFF", "#9A9A9A", "#0078D4", "#60CDFF", false, "#0078D4", false),
        new("obsidian", "Obsidian", "Windows 11 Mica dark with teal accent",
            "#111111", "#1A1A1A", "#202020", "#F5F5F5", "#8A8A8A", "#60CDFF", "#98EBFF", false, "#60CDFF", false),
        new("sapphire", "Sapphire", "Deep navy with electric blue accent",
            "#0A1628", "#0F1D30", "#15253D", "#E8F0FE", "#7B93B5", "#4CC2FF", "#80D4FF", false, "#4CC2FF", false),
        new("amethyst", "Amethyst", "Rich purple dark with violet accent",
            "#13111C", "#1A1726", "#221E30", "#F0ECF9", "#8E82A6", "#B47EFF", "#D4A8FF", false, "#B47EFF", false),
        new("emerald", "Emerald", "Forest dark with green accent",
            "#0D1510", "#121E17", "#18281E", "#ECF5EF", "#7FA38D", "#4ECC7A", "#7AEAA3", false, "#4ECC7A", false),
        new("rose", "Rose", "Warm dark with pink accent",
            "#181114", "#22161A", "#2D1C22", "#FBF0F2", "#A38088", "#FF6B8A", "#FF9AB5", false, "#FF6B8A", false),
        new("new-haven", "New 9to1", "Phase 1 mockup palette",
            "#F1F8E9", "#FFFFFF", "#F7F7F7", "#050505", "#646464", "#6FE9F0", "#0078D4", true, "#6FE9F0", false),
        new("light", "Light", "Clean Windows 11 Mica light",
            "#F3F3F3", "#FFFFFF", "#F9F9F9", "#1A1A1A", "#616161", "#005FB8", "#0078D4", true, "#005FB8", true),
        new("midnight", "Midnight", "Original deep teal theme",
            "#080B10", "#0D1118", "#111721", "#EDF2F7", "#8B98AA", "#72E0BD", "#5AA6FF", false, "#72E0BD", false)
    ];

    /// <summary>
    /// Gets or updates themes, the bindable or domain state represented by this property.
    /// </summary>
    public IReadOnlyList<HavenThemePreset> Themes => BuiltInThemes.Concat(_preferences.CustomThemes).ToArray();
    /// <summary>
    /// Gets or updates theme id, the bindable or domain state represented by this property.
    /// </summary>
    public string ThemeId => _preferences.ThemeId;
    /// <summary>Gets the current four-position HavenUI brightness appearance.</summary>
    public HavenUiAppearance Appearance => _homeAppearancePresentation ?? _preferences.HavenUiAppearance;
    /// <summary>
    /// Gets the active theme.
    ///
    /// The persisted value is authored by <see cref="ApplyThemeChoice"/> using CUI's
    /// catalogue, so it must be parsed with CUI's parser too. Reading it back through
    /// HavenThemeCatalog made the write and read paths disagree: selecting Professional
    /// persisted "Professional", which the legacy parser did not recognise and silently
    /// replaced with Glow. Parsing through CUI keeps the two consistent and gives the
    /// specification's Professional fallback. <see cref="LegacyThemeFor"/> is the M2 seam that
    /// will retire this projection entirely.
    /// </summary>
    public HavenUiTheme Theme => LegacyThemeFor(_homeThemePresentation ?? CuiThemeCatalog.Parse(_preferences.HavenUiThemeName));
    /// <summary>Reports whether a semantic accent palette overrides surface accents. Effective: requires a valid palette name.</summary>
    public bool OverrideAccentColour => _preferences.OverrideAccentColour && AccentColourCatalog.Parse(_preferences.AccentColourName) is not null;
    /// <summary>Gets the selected accent palette name, or null when unset or unrecognised.</summary>
    public string? AccentColourSelection => AccentColourCatalog.Parse(_preferences.AccentColourName) is null ? null : _preferences.AccentColourName;
    /// <summary>Gets the user-selected UI font family name, or null for bundled Montserrat.</summary>
    public string? FontPreference => _preferences.FontFamilyName;
    /// <summary>Reports whether the user profile picture should render.</summary>
    public bool UserAvatarEnabled => _preferences.UserAvatarEnabled;
    /// <summary>Reports whether the Haven profile picture should render.</summary>
    public bool HavenAvatarEnabled => _preferences.HavenAvatarEnabled;
    /// <summary>Gets the installed app key selected for normal new tabs, if any.</summary>
    public string? DefaultTabAppKey => _preferences.DefaultTabAppKey;
    /// <summary>
    /// Gets or updates default model, the bindable or domain state represented by this property.
    /// </summary>
    public string? DefaultModel => Volatile.Read(ref _homeSelection) is { } active
        ? active.Name : _preferences.DefaultModel;

    // The authenticated Home route has its own durable owner. Legacy consumers
    // read that same choice while its host is alive. Never copy a personal
    // model or its identity into the shared device preferences on every tab.
    private sealed record HomeSelection(object Owner, string? Name);
    private HomeSelection? _homeSelection;

    internal void ProjectHomeSelection(object owner, string? name) =>
        Volatile.Write(ref _homeSelection, new HomeSelection(owner, name));

    internal void WithdrawHomeSelection(object owner)
    {
        var current = Volatile.Read(ref _homeSelection);
        if (current is not null && ReferenceEquals(current.Owner, owner))
            Interlocked.CompareExchange(ref _homeSelection, null, current);
    }
    /// <summary>
    /// Gets or updates default effort, the bindable or domain state represented by this property.
    /// </summary>
    public EffortLevel DefaultEffort => Enum.TryParse<EffortLevel>(_preferences.DefaultEffort, true, out var effort) ? effort : EffortLevel.Medium;
    /// <summary>
    /// Gets or updates auto switch compatible models, the bindable or domain state represented by this property.
    /// </summary>
    public bool AutoSwitchCompatibleModels => _preferences.AutoSwitchCompatibleModels;
    /// <summary>
    /// Gets or updates show agentic in chat, the bindable or domain state represented by this property.
    /// </summary>
    public bool ShowAgenticInChat => _preferences.ShowAgenticInChat;
    /// <summary>
    /// Gets or updates vertical tabs, the bindable or domain state represented by this property.
    /// </summary>
    public bool VerticalTabs => _preferences.VerticalTabs;
    /// <summary>
    /// Gets or updates confidence meter, the bindable or domain state represented by this property.
    /// </summary>
    public bool ConfidenceMeter => _preferences.ConfidenceMeter;
    /// <summary>
    /// Gets or updates auto compact context, the bindable or domain state represented by this property.
    /// </summary>
    public bool AutoCompactContext => _preferences.AutoCompactContext;
    /// <summary>
    /// Gets or updates compact at percent, the bindable or domain state represented by this property.
    /// </summary>
    public int CompactAtPercent => Math.Clamp(_preferences.CompactAtPercent, 50, 95);
    /// <summary>
    /// Gets or updates adaptive help, the bindable or domain state represented by this property.
    /// </summary>
    public bool AdaptiveHelp => _preferences.AdaptiveHelp;
    /// <summary>
    /// Gets or updates browser side assistant, the bindable or domain state represented by this property.
    /// </summary>
    public bool BrowserSideAssistant => _preferences.BrowserSideAssistant;
    /// <summary>Reports whether Haven should start Ollama when a local-model send finds it offline.</summary>
    public bool AutoWakeOllama => _preferences.AutoWakeOllama;
    /// <summary>Reports whether Generative UI may replace Haven's launcher-selected base theme.</summary>
    public bool GenerativeUiEnabled => _preferences.GenerativeUiEnabled;
    

    

    /// <summary>Reports whether local models should stay loaded when Haven's main UI is closed.</summary>
    public bool AlwaysLoaded => DulchePolicy == "always";
    public bool EnableProjectTasks => _preferences.EnableProjectTasks;
    public void SetProjectTasks(bool enabled)
    {
        if (RecoveryState != UserPreferenceRecoveryState.None)
            throw new InvalidOperationException("Recover your preferences before changing project access.");
        _preferences = _preferences with { EnableProjectTasks = enabled };
        Save();
    }

    // This one decision is needed before the desktop provider graph exists.
    // Read the same canonical document without constructing a preference owner
    // or writing migrations, and keep the default disabled on any read failure.
    internal static bool ProjectTasksRequestedAtLaunch()
    {
        if (!OperatingSystem.IsLinux() || Environment.GetCommandLineArgs().Contains("--safe-mode")) return false;
        try
        {
            var configured = Environment.GetEnvironmentVariable("HAVEN_DATA_DIR");
            var root = string.IsNullOrWhiteSpace(configured)
                ? Path.Combine(Haven.Infrastructure.AppPaths.ResolveApplicationDataDirectory(), "Haven")
                : Path.GetFullPath(configured);
            var file = Path.Combine(root, "preferences.json");
            if (!File.Exists(file) || new FileInfo(file).LinkTarget != null) return false;
            var document = HomeNativePreferenceFile.Read(file);
            return document["enableProjectTasks"] is JsonValue flag && flag.TryGetValue<bool>(out var enabled) && enabled;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }
    public string DulchePolicy => _preferences.DulchePolicy ?? (_preferences.AlwaysLoaded ? "always" : "never");

    public void SetDulchePolicy(string policy)
    {
        if (!DulcheLocalClient.Policies.Contains(policy)) throw new ArgumentOutOfRangeException(nameof(policy));
        _preferences = _preferences with { DulchePolicy = policy, AlwaysLoaded = policy == "always" };
        Save();
    }
    /// <summary>Returns user-created Voice Profiles persisted in the local preference store.</summary>
    public IReadOnlyList<VoiceProfile> CustomVoiceProfiles => _preferences.CustomVoiceProfiles;
    /// <summary>
    /// Gets or updates generation options, the bindable or domain state represented by this property.
    /// </summary>
    public GenerationOptions GenerationOptions => new(Math.Clamp(_preferences.Temperature, 0, 2), Math.Clamp(_preferences.ContextLimit, 2048, 262144), Math.Clamp(_preferences.ActionLimit, 1, 100));
    /// <summary>
    /// Gets or updates file permission, the bindable or domain state represented by this property.
    /// </summary>
    public PermissionMode FilePermission => ParsePermission(_preferences.FilePermission);
    /// <summary>
    /// Gets or updates command permission, the bindable or domain state represented by this property.
    /// </summary>
    public PermissionMode CommandPermission => ParsePermission(_preferences.CommandPermission);
    /// <summary>
    /// Gets or updates browser permission, the bindable or domain state represented by this property.
    /// </summary>
    public PermissionMode BrowserPermission => ParsePermission(_preferences.BrowserPermission);
    /// <summary>
    /// Gets or updates computer permission, the bindable or domain state represented by this property.
    /// </summary>
    public PermissionMode ComputerPermission => ParsePermission(_preferences.ComputerPermission);
    /// <summary>
    /// Gets or updates snapshot, the bindable or domain state represented by this property.
    /// </summary>
    public HavenPreferenceSnapshot Snapshot => new(AutoSwitchCompatibleModels, ShowAgenticInChat, VerticalTabs, ConfidenceMeter,
        AutoCompactContext, CompactAtPercent, AdaptiveHelp, BrowserSideAssistant, AutoWakeOllama, GenerationOptions.Temperature,
        GenerationOptions.ContextLimit, GenerationOptions.ActionLimit, FilePermission, CommandPermission, BrowserPermission, ComputerPermission);

    /// <summary>
    /// Performs the apply theme step owned by this component.
    /// </summary>
    public void ApplyTheme(string themeId, bool save = true)
    {
        var theme = Themes.FirstOrDefault(item => item.Id.Equals(themeId, StringComparison.OrdinalIgnoreCase));
        ApplyAppearance(theme?.Light == false ? HavenUiAppearance.Dark : HavenUiAppearance.Bright, save);
    }

    // Kept temporarily for persisted-theme migration tests. The production
    // Settings and startup paths no longer call this superseded theme engine.
    private void ApplyLegacyTheme(string themeId, bool save = true)
    {
        var themes = Themes;
        var theme = themes.FirstOrDefault(item => item.Id.Equals(themeId, StringComparison.OrdinalIgnoreCase)) ?? themes[0];

        // Resolve "system" theme: use OS accent color if available
        if (theme.Id == "system")
        {
            var osAccent = GetSystemAccentColor();
            if (osAccent is not null)
                theme = theme with { NubColor = $"#{osAccent.Value.R:X2}{osAccent.Value.G:X2}{osAccent.Value.B:X2}", Accent = $"#{osAccent.Value.R:X2}{osAccent.Value.G:X2}{osAccent.Value.B:X2}" };
        }

        _preferences = _preferences with { ThemeId = theme.Id };
        var application = Avalonia.Application.Current;
        if (application is not null)
        {
            application.RequestedThemeVariant = theme.Light ? ThemeVariant.Light : ThemeVariant.Dark;
            var background = Color.Parse(theme.Background);
            var panel = Color.Parse(theme.Panel);
            var panel2 = Color.Parse(theme.Panel2);
            var text = Color.Parse(theme.Text);
            var muted = Color.Parse(theme.Muted);
            var accent = Color.Parse(theme.Accent);
            var blue = Color.Parse(theme.Blue);
            var nub = Color.Parse(theme.NubColor);

            // Mica-style layered backgrounds — truly transparent, let the system Mica backdrop do the work
            Set(application, "HavenBackgroundBrush", Color.FromArgb(theme.Light ? (byte)92 : (byte)70, background.R, background.G, background.B));
            Set(application, "HavenElevatedBrush", Color.FromArgb(theme.Light ? (byte)220 : (byte)190, panel.R, panel.G, panel.B));
            Set(application, "HavenPanelBrush", Color.FromArgb(theme.Light ? (byte)176 : (byte)118, panel.R, panel.G, panel.B));
            Set(application, "HavenPanel2Brush", Color.FromArgb(theme.Light ? (byte)218 : (byte)164, panel2.R, panel2.G, panel2.B));
            Set(application, "HavenPanel3Brush", Color.FromArgb(theme.Light ? (byte)238 : (byte)198, panel2.R, panel2.G, panel2.B));
            Set(application, "HavenPanelHoverBrush", Color.FromArgb(theme.Light ? (byte)96 : (byte)72, text.R, text.G, text.B));
            Set(application, "HavenButtonBrush", Color.FromArgb(theme.Light ? (byte)198 : (byte)46, panel2.R, panel2.G, panel2.B));
            Set(application, "HavenButtonHoverBrush", Color.FromArgb(theme.Light ? (byte)230 : (byte)70, text.R, text.G, text.B));
            Set(application, "HavenButtonPressedBrush", Color.FromArgb(theme.Light ? (byte)175 : (byte)32, text.R, text.G, text.B));
            Set(application, "HavenFocusBrush", Color.FromArgb(180, accent.R, accent.G, accent.B));
            Set(application, "SurfaceCardBrush", Color.FromArgb(theme.Light ? (byte)218 : (byte)164, panel2.R, panel2.G, panel2.B));
            Set(application, "TextPrimaryBrush", text);

            // Text hierarchy
            Set(application, "HavenTextBrush", text);
            Set(application, "HavenTextSoftBrush", Mix(text, muted, .22));
            Set(application, "HavenMutedBrush", muted);
            Set(application, "HavenMuted2Brush", Mix(muted, background, .20));

            // Accent colors — semi-transparent soft brushes for Mica layering
            Set(application, "HavenAccentInkBrush", theme.Light ? Colors.White : Color.Parse("#000000"));
            Set(application, "HavenAccentSoftBrush", Color.FromArgb(40, accent.R, accent.G, accent.B));
            Set(application, "HavenBlueSoftBrush", Color.FromArgb(40, blue.R, blue.G, blue.B));

            // Persisted pre-HavenUI themes are upgraded into the same three
            // visibly non-flat gradient tiers as current page palettes.
            HavenUiResourceApplier.ApplyAccentPalette(HavenAccentPalette.FromAnchors(
                accent,
                blue,
                nub,
                theme.Light ? Colors.White : Color.Parse("#000000"),
                Color.FromArgb(40, accent.R, accent.G, accent.B),
                panel));

            // Borders — minimal Windows 11 style
            var line = Mix(panel2, text, theme.CardBorder ? .16 : .09);
            var strongLine = Mix(panel2, text, theme.CardBorder ? .25 : .17);
            Set(application, "HavenLineBrush", Color.FromArgb(theme.Light ? (byte)105 : (byte)68, line.R, line.G, line.B));
            Set(application, "HavenLineStrongBrush", Color.FromArgb(theme.Light ? (byte)145 : (byte)105, strongLine.R, strongLine.G, strongLine.B));
            Set(application, "StrokeBrush", Color.FromArgb(theme.Light ? (byte)145 : (byte)105, strongLine.R, strongLine.G, strongLine.B));
            application.Resources["HavenAcrylicTintColor"] = panel2;
            application.Resources["HavenAcrylicFallbackColor"] = Color.FromArgb(246, panel2.R, panel2.G, panel2.B);

            // Sidebar accent nub color
            Set(application, "HavenNubBrush", nub);
        }
        if (save) Save();
    }

    /// <summary>
    /// Retrieves system accent color for the current operation.
    /// </summary>
    private static Color? GetSystemAccentColor()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // Try AccentColorMenu first (Windows 10 1903+)
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                var value = key?.GetValue("AccentColorMenu") as int[];
                if (value is { Length: 4 })
                {
                    // ABGR format: [0]=alpha, [1]=blue, [2]=green, [3]=red
                    byte r = (byte)((value[3] >> 0) & 0xFF);
                    byte g = (byte)((value[2] >> 0) & 0xFF);
                    byte b = (byte)((value[1] >> 0) & 0xFF);
                    if (r != 0 || g != 0 || b != 0)
                        return Color.FromArgb(255, r, g, b);
                }
                // Fallback: try DWM colorization
                using var dwmKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
                var accentValue = dwmKey?.GetValue("AccentColor") as int?;
                if (accentValue.HasValue && accentValue.Value != 0)
                {
                    uint v = (uint)accentValue.Value;
                    return Color.FromArgb(255, (byte)(v & 0xFF), (byte)((v >> 8) & 0xFF), (byte)((v >> 16) & 0xFF));
                }
            }
        }
        catch { }
        // Default Windows 11 blue
        return Color.Parse("#0078D4");
    }

    /// <summary>
    /// Performs the set model defaults step owned by this component.
    /// </summary>
    public void SetModelDefaults(string? model, EffortLevel effort)
    {
        _preferences = _preferences with { DefaultModel = string.IsNullOrWhiteSpace(model) ? null : model, DefaultEffort = effort.ToString() };
        Save();
    }

    public IReadOnlyList<string> TranslationTargets => _preferences.TranslationTargets ?? [];
    public void SetTranslationTargets(IReadOnlyList<string> choices)
    {
        var targets = TranslationLanguage.Resolve(choices);
        if (targets.Count != choices.Count) throw new ArgumentException("Choose distinct target languages.");
        var previous = _preferences;
        _preferences = _preferences with { TranslationTargets = targets.Select(l => l.Code).ToArray() };
        try { Save(); }
        catch { _preferences = previous; throw; }
    }

    /// <summary>Returns this Space's saved active-task submit mode. An unsaved Research Space defaults
    /// to Steer; an unsaved non-Research Space returns null so its existing DEC-006 default remains in force.</summary>
    public SpaceSubmitMode? GetSpaceSubmitMode(Guid spaceId, bool isResearch)
    {
        if (spaceId == Guid.Empty) throw new ArgumentException("A stable Space ID is required.", nameof(spaceId));
        if (_preferences.SpaceSubmitModes is { } modes && modes.TryGetValue(spaceId, out var saved) && Enum.IsDefined(saved))
            return saved;
        return isResearch ? SpaceSubmitMode.Steer : null;
    }

    /// <summary>Persisted presentation scope for Tasks. Only the task owner can authorise a read,
    /// including when the presentation requests all permitted tasks.</summary>
    public TaskShownScope ShownTasks => Enum.IsDefined(_preferences.ShownTasks)
        ? _preferences.ShownTasks : TaskShownScope.AllTasks;

    public void SetShownTasks(TaskShownScope scope)
    {
        if (!Enum.IsDefined(scope)) throw new ArgumentOutOfRangeException(nameof(scope), scope, "Unsupported shown-task scope.");
        _preferences = _preferences with { ShownTasks = scope };
        Save();
    }

    /// <summary>Persists one typed submit-mode override under the stable Space ID.</summary>
    public void SetSpaceSubmitMode(Guid spaceId, SpaceSubmitMode mode)
    {
        if (spaceId == Guid.Empty) throw new ArgumentException("A stable Space ID is required.", nameof(spaceId));
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported Space submit mode.");
        var modes = _preferences.SpaceSubmitModes is { } existing
            ? new Dictionary<Guid, SpaceSubmitMode>(existing)
            : [];
        modes[spaceId] = mode;
        _preferences = _preferences with { SpaceSubmitModes = modes };
        Save();
    }

    /// <summary>Removes one saved Space override so the applicable Research/DEC-006 default resumes.</summary>
    public bool ClearSpaceSubmitMode(Guid spaceId)
    {
        if (spaceId == Guid.Empty) throw new ArgumentException("A stable Space ID is required.", nameof(spaceId));
        if (_preferences.SpaceSubmitModes is not { } existing || !existing.ContainsKey(spaceId)) return false;
        var modes = new Dictionary<Guid, SpaceSubmitMode>(existing);
        modes.Remove(spaceId);
        _preferences = _preferences with { SpaceSubmitModes = modes };
        Save();
        return true;
    }

    /// <summary>Persists a registry key without deleting it when that app is temporarily unavailable.</summary>
    public void SetDefaultTabAppKey(string? appKey)
    {
        _preferences = _preferences with
        {
            DefaultTabAppKey = string.IsNullOrWhiteSpace(appKey) ? null : appKey.Trim()
        };
        Save();
    }

    /// <summary>
    /// Performs the set advanced model options step owned by this component.
    /// </summary>
    public void SetAdvancedModelOptions(double temperature, int contextLimit, int actionLimit)
    {
        _preferences = _preferences with
        {
            Temperature = Math.Clamp(temperature, 0, 2),
            ContextLimit = Math.Clamp(contextLimit, 2048, 262144),
            ActionLimit = Math.Clamp(actionLimit, 1, 100)
        };
        Save();
    }

    /// <summary>
    /// Performs the set feature options step owned by this component.
    /// </summary>
    public void SetFeatureOptions(bool autoSwitch, bool showAgenticInChat, bool verticalTabs, bool confidenceMeter,
        bool autoCompact, int compactAtPercent, bool adaptiveHelp, bool browserSideAssistant, bool autoWakeOllama)
    {
        _preferences = _preferences with
        {
            AutoSwitchCompatibleModels = autoSwitch,
            ShowAgenticInChat = showAgenticInChat,
            VerticalTabs = verticalTabs,
            ConfidenceMeter = confidenceMeter,
            AutoCompactContext = autoCompact,
            CompactAtPercent = Math.Clamp(compactAtPercent, 50, 95),
            AdaptiveHelp = adaptiveHelp,
            BrowserSideAssistant = browserSideAssistant,
            AutoWakeOllama = autoWakeOllama
        };
        Save();
    }

    /// <summary>
    /// Enables or disables Generative UI theme application at startup.
    /// </summary>
    public void SetGenerativeUiEnabled(bool enabled)
    {
        _preferences = _preferences with { GenerativeUiEnabled = enabled };
        Save();
    }

    /// <summary>
    /// Enables or disables model residency (Always Loaded).
    /// When enabled, the configured local model stays loaded after Haven's main UI closes.
    /// </summary>

    


    


    public void SetAlwaysLoaded(bool alwaysLoaded)
    {
        SetDulchePolicy(alwaysLoaded ? "always" : "never");
    }

    public void UpsertCustomVoiceProfile(VoiceProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var profiles = _preferences.CustomVoiceProfiles
            .Where(existing => !existing.Id.Equals(profile.Id, StringComparison.OrdinalIgnoreCase))
            .Append(profile with { IsBuiltIn = false })
            .ToArray();
        _preferences = _preferences with { CustomVoiceProfiles = profiles };
        Save();
    }

    public bool RemoveCustomVoiceProfile(string id)
    {
        var profiles = _preferences.CustomVoiceProfiles
            .Where(profile => !profile.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (profiles.Length == _preferences.CustomVoiceProfiles.Count) return false;
        _preferences = _preferences with { CustomVoiceProfiles = profiles };
        Save();
        return true;
    }

    /// <summary>
    /// Performs the set tool permissions step owned by this component.
    /// </summary>
    public void SetToolPermissions(PermissionMode file, PermissionMode command, PermissionMode browser, PermissionMode computer)
    {
        _preferences = _preferences with
        {
            FilePermission = file.ToString(),
            CommandPermission = command.ToString(),
            BrowserPermission = browser.ToString(),
            ComputerPermission = computer.ToString()
        };
        Save();
    }

    /// <summary>
    /// Performs the save custom theme step owned by this component.
    /// </summary>
    public HavenThemePreset SaveCustomTheme(HavenThemePreset theme)
    {
        _ = Color.Parse(theme.Background);
        _ = Color.Parse(theme.Panel);
        _ = Color.Parse(theme.Panel2);
        _ = Color.Parse(theme.Text);
        _ = Color.Parse(theme.Muted);
        _ = Color.Parse(theme.Accent);
        _ = Color.Parse(theme.Blue);
        if (!string.IsNullOrWhiteSpace(theme.NubColor) && theme.NubColor != "#00000000")
            _ = Color.Parse(theme.NubColor);
        var id = string.IsNullOrWhiteSpace(theme.Id) || BuiltInThemes.Any(item => item.Id.Equals(theme.Id, StringComparison.OrdinalIgnoreCase))
            ? "custom-" + Guid.NewGuid().ToString("N")
            : theme.Id;
        var saved = theme with { Id = id, Name = string.IsNullOrWhiteSpace(theme.Name) ? "Custom theme" : theme.Name.Trim() };
        var custom = _preferences.CustomThemes.Where(item => !item.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).Append(saved).ToArray();
        _preferences = _preferences with { CustomThemes = custom };
        Save();
        return saved;
    }

    /// <summary>
    /// Performs the load step owned by this component.
    /// </summary>
    private Preferences Load()
    {
        _preferenceBaseline = HomeNativePreferenceFile.Read(_path);
        return _preferenceBaseline.Deserialize<Preferences>(JsonOptions) ?? Preferences.Default;
    }

    private void Save(bool writeAppearance = false, bool writeAccent = false)
    {
        var proposed = JsonSerializer.SerializeToNode(_preferences, JsonOptions)!.AsObject();
        // The native record can carry display and accent settings without legacy fields.
        // Preserve them when a legacy save would otherwise serialize unset defaults.
        if (_preferenceBaseline[HomeNativePreferenceFile.ThemeKey] is not null)
        {
            if (!writeAppearance && !_preferenceBaseline.ContainsKey("havenUiAppearance"))
                proposed.Remove("havenUiAppearance");
            if (!writeAccent && !_preferenceBaseline.ContainsKey("overrideAccentColour") && !_preferenceBaseline.ContainsKey("accentColourName"))
            {
                proposed.Remove("overrideAccentColour");
                proposed.Remove("accentColourName");
            }
        }
        try
        {
            var committed = HomeNativePreferenceFile.MergeLegacy(_path, _preferenceBaseline, proposed, ProjectLegacyHomeTheme);
            _preferenceBaseline = committed;
            _preferences = committed.Deserialize<Preferences>(JsonOptions) ?? throw new InvalidDataException("Native preferences could not be observed after save.");
        }
        catch
        {
            _preferences = _preferenceBaseline.Deserialize<Preferences>(JsonOptions) ?? Preferences.Default;
            throw;
        }
    }

    /// <summary>
    /// Performs the set step owned by this component.
    /// </summary>
    private static void Set(Avalonia.Application application, string key, Color value) => application.Resources[key] = new SolidColorBrush(value);

    /// <summary>
    /// Performs the mix step owned by this component.
    /// </summary>
    private static Color Mix(Color first, Color second, double weight)
    {
        byte Blend(byte a, byte b) => (byte)Math.Clamp(Math.Round(a * (1 - weight) + b * weight), 0, 255);
        return Color.FromArgb(255, Blend(first.R, second.R), Blend(first.G, second.G), Blend(first.B, second.B));
    }

    /// <summary>
    /// Performs the parse permission step owned by this component.
    /// </summary>
    private static PermissionMode ParsePermission(string? value) =>
        Enum.TryParse<PermissionMode>(value, true, out var mode) ? mode : PermissionMode.Ask;

    /// <summary>
    /// Represents preferences and keeps its related state and behavior together.
    /// </summary>
    private sealed partial record Preferences
    {
        /// <summary>
        /// Gets or updates default, the bindable or domain state represented by this property.
        /// </summary>
        public static Preferences Default => new();
        /// <summary>
        /// Gets or updates theme id, the bindable or domain state represented by this property.
        /// </summary>
        public string ThemeId { get; init; } = "system";
        /// <summary>Gets the canonical four-position HavenUI appearance.</summary>
        public HavenUiAppearance HavenUiAppearance { get; init; } = HavenStartupExperiencePolicy.Appearance;
        /// <summary>Distinguishes migrated preference files from theme-only legacy files.</summary>
        public int HavenUiAppearanceVersion { get; init; }
        /// <summary>Saved theme identity; unsupported names are preserved and Home resolves an explicit Professional fallback.</summary>
        public string HavenUiThemeName { get; init; } = "Professional";
        /// <summary>Whether a semantic accent palette overrides surface accent hues.</summary>
        public bool OverrideAccentColour { get; init; }
        /// <summary>Persisted accent palette name, or null when following surface hues.</summary>
        public string? AccentColourName { get; init; }
        /// <summary>User-selected UI font family name, or null for bundled Montserrat.</summary>
        public string? FontFamilyName { get; init; }
        /// <summary>Whether the user profile picture renders on identity surfaces. Default off.</summary>
        public bool UserAvatarEnabled { get; init; }
        /// <summary>Whether the Haven profile picture renders on identity surfaces. Default off.</summary>
        public bool HavenAvatarEnabled { get; init; }
        /// <summary>
        /// Gets or updates default model, the bindable or domain state represented by this property.
        /// </summary>
        public string? DefaultModel { get; init; }
        /// <summary>Installed mode/application registry key used for normal new tabs.</summary>
        public string? DefaultTabAppKey { get; init; }
        /// <summary>
        /// Gets or updates default effort, the bindable or domain state represented by this property.
        /// </summary>
        public string DefaultEffort { get; init; } = EffortLevel.Medium.ToString();
        /// <summary>Per-Space active-task submit overrides; missing entries retain the relevant default.</summary>
        public string[]? TranslationTargets { get; init; }
        public Dictionary<Guid, SpaceSubmitMode> SpaceSubmitModes { get; init; } = [];
        public TaskShownScope ShownTasks { get; init; } = TaskShownScope.AllTasks;
        /// <summary>
        /// Gets or updates auto switch compatible models, the bindable or domain state represented by this property.
        /// </summary>
        public bool AutoSwitchCompatibleModels { get; init; } = true;
        /// <summary>
        /// Gets or updates show agentic in chat, the bindable or domain state represented by this property.
        /// </summary>
        public bool ShowAgenticInChat { get; init; }
        /// <summary>
        /// Gets or updates vertical tabs, the bindable or domain state represented by this property.
        /// </summary>
        public bool VerticalTabs { get; init; }
        /// <summary>
        /// Gets or updates confidence meter, the bindable or domain state represented by this property.
        /// </summary>
        public bool ConfidenceMeter { get; init; } = true;
        /// <summary>
        /// Gets or updates auto compact context, the bindable or domain state represented by this property.
        /// </summary>
        public bool AutoCompactContext { get; init; } = true;
        /// <summary>
        /// Gets or updates compact at percent, the bindable or domain state represented by this property.
        /// </summary>
        public int CompactAtPercent { get; init; } = 82;
        /// <summary>
        /// Gets or updates adaptive help, the bindable or domain state represented by this property.
        /// </summary>
        public bool AdaptiveHelp { get; init; } = true;
        /// <summary>
        /// Gets or updates browser side assistant, the bindable or domain state represented by this property.
        /// </summary>
        public bool BrowserSideAssistant { get; init; } = true;
        /// <summary>Gets whether local-model sends may launch Ollama automatically.</summary>
        public bool AutoWakeOllama { get; init; } = true;
        /// <summary>
        /// Gets whether Generative UI is allowed to override the base Haven theme.
        /// Disabled is the safe default for existing preference files that predate this setting.
        /// </summary>
        public bool GenerativeUiEnabled { get; init; }




        /// <summary>
        /// Gets whether local models should remain loaded when Haven's main UI is closed.
        /// Enables faster reopen and background task continuity at the cost of memory.
        /// </summary>
        public bool EnableProjectTasks { get; init; }
        public bool AlwaysLoaded { get; init; }
        public string? DulchePolicy { get; init; }
        public IReadOnlyList<VoiceProfile> CustomVoiceProfiles { get; init; } = [];
        /// <summary>
        /// Gets or updates temperature, the bindable or domain state represented by this property.
        /// </summary>
        public double Temperature { get; init; } = 0.7;
        /// <summary>
        /// Gets or updates context limit, the bindable or domain state represented by this property.
        /// </summary>
        public int ContextLimit { get; init; } = 32768;
        /// <summary>
        /// Gets or updates action limit, the bindable or domain state represented by this property.
        /// </summary>
        public int ActionLimit { get; init; } = 24;
        /// <summary>
        /// Gets or updates file permission, the bindable or domain state represented by this property.
        /// </summary>
        public string FilePermission { get; init; } = PermissionMode.Ask.ToString();
        /// <summary>
        /// Gets or updates command permission, the bindable or domain state represented by this property.
        /// </summary>
        public string CommandPermission { get; init; } = PermissionMode.Ask.ToString();
        /// <summary>
        /// Gets or updates browser permission, the bindable or domain state represented by this property.
        /// </summary>
        public string BrowserPermission { get; init; } = PermissionMode.Ask.ToString();
        /// <summary>
        /// Gets or updates computer permission, the bindable or domain state represented by this property.
        /// </summary>
        public string ComputerPermission { get; init; } = PermissionMode.Ask.ToString();
        /// <summary>
        /// Gets or updates custom themes, the bindable or domain state represented by this property.
        /// </summary>
        public IReadOnlyList<HavenThemePreset> CustomThemes { get; init; } = [];
    }
}

public enum UserPreferenceRecoveryState
{
    None,
    Corrupt,
    Incompatible,
    Unreadable
}
