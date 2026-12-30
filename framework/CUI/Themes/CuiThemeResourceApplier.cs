// CUI Theme Resource Applier — ported from HavenUiResourceApplier.cs.
// Original source: 9to1 Workspace/shared/src/Haven.Desktop/HavenUI/Tokens/HavenUiResourceApplier.cs
//
// Applies one canonical CUI semantic palette to application resources.
// Existing resource names remain aliases while screens migrate to the clearer
// semantic names; both sets always resolve to the same colour values.

using Avalonia;
using Avalonia.Media;
using Avalonia.Controls;

namespace CakeOS.Cui.Themes;

/// <summary>
/// Applies one canonical CUI semantic palette to application resources.
/// </summary>
public static class CuiThemeResourceApplier
{
    public static event EventHandler? PaletteChanged;

    private const string PublishedAccessibilityKey = "CuiPublishedAccessibilitySettings";

    /// <summary>The complete immutable accessibility input of the currently published
    /// application palette. This observes the existing resource owner, not a preference store.</summary>
    public static CuiAccessibilitySettings PublishedAccessibility
    {
        get
        {
            var application = Application.Current;
            return application is not null && application.Resources.TryGetResource(
                PublishedAccessibilityKey, application.ActualThemeVariant, out var value) &&
                value is CuiAccessibilitySettings settings ? settings : CuiAccessibilitySettings.Default;
        }
    }

    /// <summary>
    /// Applies the given palette to Avalonia Application.Current.Resources.
    /// Sets all semantic brushes, corner radii, motion scale, and accent gradients.
    /// </summary>
    public static void Apply(
        CuiPalette palette,
        CuiAccessibilitySettings? accessibility = null,
        CuiLocalizationContext? localization = null,
        CuiAppearance? appearanceOverride = null,
        CuiCustomTheme? customTheme = null)
    {
        if (appearanceOverride is { } appearance && !Enum.IsDefined(appearance))
            throw new ArgumentOutOfRangeException(nameof(appearanceOverride));
        var settings = (accessibility ?? CuiAccessibilitySettings.Default).Validate();
        var custom = customTheme?.Validate();
        palette = CuiAccessibilityPalette.Resolve(palette, settings);
        var application = Application.Current;
        var provider = application?.Resources as IResourceProvider;
        var ownsResources = application is not null && ReferenceEquals(provider?.Owner, application);
        // Keep the dictionary and legacy brush identities, but disconnect its
        // notification owner while updating the palette. Reattachment publishes
        // the completed palette instead of invalidating every control per token.
        if (ownsResources) provider!.RemoveOwner(application!);
        try
        {
            if (application is not null)
                CuiCustomThemeResourceApplier.ClearFromResources(application.Resources);
            ApplyCore(palette, settings, localization, appearanceOverride);
            if (application is not null)
            {
                if (custom is not null)
                    CuiCustomThemeResourceApplier.ApplyToResources(application.Resources, custom, settings);
                application.Resources["CuiEffectiveThemeName"] = custom?.Name ?? CuiThemeCatalog.Name(palette.Theme);
                // Publish the same validated input after all palette/custom resources,
                // within the existing batch and before its owner is reattached.
                application.Resources[PublishedAccessibilityKey] = settings;
            }
        }
        finally
        {
            if (ownsResources) provider!.AddOwner(application!);
        }
        PaletteChanged?.Invoke(null, EventArgs.Empty);
    }

    private static void ApplyCore(
        CuiPalette palette,
        CuiAccessibilitySettings settings,
        CuiLocalizationContext? localization,
        CuiAppearance? appearanceOverride)
    {
        var isDark = Luminance(palette.Text) > Luminance(palette.Panel);
        var disabledText = WithAlpha(palette.Muted, 0x88);
        var overlay = WithAlpha(palette.Panel, isDark ? (byte)0xF2 : (byte)0xF7);
        var input = InputSurface(palette);
        var success = Color.Parse(isDark ? "#FF76D7A0" : "#FF147A48");
        var information = palette.AccentSecondary;
        var expression = CuiThemeCatalog.Resolve(palette.Theme);
        var shadowBase = Color.Parse(isDark ? "#B8000000" : "#52000000");
        var shadow = WithAlpha(shadowBase, (byte)Math.Clamp(Math.Round(shadowBase.A * expression.ShadowOpacityScale), 0, 255));

        // === Semantic brushes (original Haven names) ===
        SetBrush("HavenBackgroundBrush", palette.TideBase);
        SetBrush("HavenTextBrush", palette.Text);
        SetBrush("HavenTextSoftBrush", palette.TextSoft);
        SetBrush("HavenMutedBrush", palette.Muted);
        SetBrush("HavenMuted2Brush", palette.Muted2);
        SetBrush("HavenPanelBrush", palette.Panel);
        SetBrush("HavenElevatedBrush", palette.Panel);
        SetBrush("HavenPanel2Brush", palette.Panel2);
        SetBrush("HavenPanel3Brush", palette.Panel3);
        SetBrush("HavenPanelHoverBrush", palette.PanelHover);
        SetBrush("HavenLineBrush", palette.Line);
        SetBrush("HavenLineStrongBrush", palette.LineStrong);
        SetBrush("HavenButtonBrush", palette.Button);
        SetBrush("HavenButtonHoverBrush", palette.ButtonHover);
        SetBrush("HavenButtonPressedBrush", palette.ButtonPressed);
        SetBrush("HavenFocusBrush", palette.Focus);

        var accents = palette.AccentPalette;
        ApplyAccentPaletteCore(accents);

        SetBrush("HavenAccentInkBrush", palette.AccentInk);
        SetBrush("HavenAccentSoftBrush", palette.AccentSoft);
        SetBrush("HavenBlueSoftBrush", palette.AccentSoft);
        SetBrush("HavenNubBrush", palette.AccentSecondary);
        SetBrush("HavenAccentBorderBrush", palette.AccentBorder);
        SetBrush("HavenAttentionBrush", palette.Attention);
        SetBrush("HavenAttentionBorderBrush", palette.AttentionBorder);

        // === CUI-prefixed semantic brushes (preferred for new code) ===
        SetBrush("CuiBackgroundBrush", palette.TideBase);
        SetBrush("CuiTextBrush", palette.Text);
        SetBrush("CuiTextSoftBrush", palette.TextSoft);
        SetBrush("CuiMutedBrush", palette.Muted);
        SetBrush("CuiMuted2Brush", palette.Muted2);
        SetBrush("CuiPanelBrush", palette.Panel);
        SetBrush("CuiPanel2Brush", palette.Panel2);
        SetBrush("CuiPanel3Brush", palette.Panel3);
        SetBrush("CuiPanelHoverBrush", palette.PanelHover);
        SetBrush("CuiLineBrush", palette.Line);
        SetBrush("CuiLineStrongBrush", palette.LineStrong);
        SetBrush("CuiButtonBrush", palette.Button);
        SetBrush("CuiButtonHoverBrush", palette.ButtonHover);
        SetBrush("CuiButtonPressedBrush", palette.ButtonPressed);
        SetBrush("CuiFocusBrush", palette.Focus);
        SetBrush("CuiShadowBrush", shadow);
        SetBrush("CuiOverlaySurfaceBrush", overlay);
        SetBrush("CuiInputSurfaceBrush", input);
        SetBrush("CuiSuccessBrush", success);
        SetBrush("CuiWarningBrush", Color.Parse(isDark ? "#FFFFC65A" : "#FF945300"));
        SetBrush("CuiConstructionBrush", Color.Parse("#FFFFD54A"));
        SetBrush("CuiOnConstructionBrush", Color.Parse("#FF302300"));
        SetBrush("CuiErrorBrush", Color.Parse(isDark ? "#FFFF7E87" : "#FFB12736"));
        SetBrush("CuiInformationBrush", information);
        SetBrush("CuiAttentionBrush", palette.Attention);
        SetBrush("CuiAttentionBorderBrush", palette.AttentionBorder);

        // === Aliased names for backward compatibility ===
        SetBrush("StrokeBrush", palette.LineStrong);
        SetBrush("SurfaceCardBrush", palette.Panel);
        SetBrush("TextPrimaryBrush", palette.Text);

        // === Theme personality: structural tokens ===
        SetCornerRadius("CuiControlRadius", CuiThemeExpression.BaseControlRadius * expression.ControlRadiusScale);
        SetCornerRadius("CuiCardRadius", CuiThemeExpression.BaseCardRadius * expression.CardRadiusScale);
        SetCornerRadius("CuiPopupRadius", CuiThemeExpression.BasePopupRadius * expression.PopupRadiusScale);
        SetCornerRadius("HavenControlRadius", CuiThemeExpression.BaseControlRadius * expression.ControlRadiusScale);
        SetCornerRadius("HavenCardRadius", CuiThemeExpression.BaseCardRadius * expression.CardRadiusScale);
        SetCornerRadius("HavenPopupRadius", CuiThemeExpression.BasePopupRadius * expression.PopupRadiusScale);

        var resources = Application.Current?.Resources;
        if (resources is not null)
        {
            ApplyComponentResources(resources, palette, expression, settings);
            ApplyButtonForegroundResources(resources, palette);
            ApplyButtonRoleResources(resources, palette, settings);
            var effectiveMotionScale = settings.EffectiveMotionScale(expression.MotionDurationScale);
            resources["CuiMotionDurationScale"] = effectiveMotionScale;
            resources["HavenMotionDurationScale"] = effectiveMotionScale;
            resources["CuiTheme"] = palette.Theme;
            resources["CuiAppearance"] = appearanceOverride?.ToString() ?? (isDark ? "Dark" : "Bright");
            ApplyAccessibilityResources(resources, expression, settings, localization);
            ApplyLegacyScopeAliases(resources);
        }

    }

    /// <summary>
    /// Applies a generated/App-scoped three-tier accent without replacing the
    /// rest of the current CUI appearance.
    /// </summary>
    public static void ApplyAccentPalette(CuiAccentPalette accents)
    {
        ApplyAccentPaletteCore(accents);
    }

    private static void ApplyAccentPaletteCore(CuiAccentPalette accents)
    {
        SetGradient("CuiAccentBrush", accents.Primary);
        SetGradient("CuiAccentPrimaryBrush", accents.Primary);
        SetGradient("CuiAccentSecondaryBrush", accents.Secondary);
        SetGradient("CuiAccentTertiaryBrush", accents.Tertiary);
        SetGradient("CuiAccentPrimaryHoverBrush", Shift(accents.Primary, accents.Secondary.Start, 0.16));
        SetGradient("CuiAccentSecondaryHoverBrush", Shift(accents.Secondary, Colors.White, 0.08));
        SetGradient("CuiAccentTertiaryHoverBrush", Shift(accents.Tertiary, accents.Secondary.Start, 0.70));
        SetGradient("CuiAccentPressedBrush", Shift(accents.Primary, accents.Tertiary.Middle, 0.22));
        SetColour("CuiAccentPrimaryColor", accents.Primary.Middle);
        SetColour("CuiAccentSecondaryColor", accents.Secondary.Middle);
        SetColour("CuiAccentTertiaryColor", accents.Tertiary.Middle);
        SetColour("CuiAccentPrimaryGlowColor", WithAlpha(accents.Primary.Start, 0xC8));
        SetColour("CuiAccentSecondaryGlowColor", WithAlpha(accents.Secondary.Start, 0xA8));
        SetColour("CuiAccentTertiaryGlowColor", WithAlpha(accents.Tertiary.End, 0x92));
        SetGradient("PrimaryBrush", accents.Primary);
        SetBrush("CuiAccentInkBrush", accents.Foreground);
        SetBrush("CuiAccentForegroundBrush", accents.Foreground);
        SetBrush("CuiAccentSoftBrush", accents.SoftSurface);

        // Haven legacy names
        SetGradient("HavenAccentBrush", accents.Primary);
        SetGradient("HavenAccentPrimaryBrush", accents.Primary);
        SetGradient("HavenAccentSecondaryBrush", accents.Secondary);
        SetGradient("HavenAccentTertiaryBrush", accents.Tertiary);
    }

    /// <summary>
    /// Pushes theme resources into a ResourceDictionary (e.g. a newly created one
    /// that will be merged into a control's resources). Used by DefaultTheme scoping.
    /// </summary>
    public static void ApplyToResources(
        ResourceDictionary resources,
        CuiPalette palette,
        CuiAccessibilitySettings? accessibility = null,
        CuiLocalizationContext? localization = null)
    {
        ArgumentNullException.ThrowIfNull(resources);
        var settings = (accessibility ?? CuiAccessibilitySettings.Default).Validate();
        palette = CuiAccessibilityPalette.Resolve(palette, settings);
        var isDark = Luminance(palette.Text) > Luminance(palette.Panel);
        var expression = CuiThemeCatalog.Resolve(palette.Theme);
        var shadowBase = Color.Parse(isDark ? "#B8000000" : "#52000000");
        var shadow = WithAlpha(shadowBase, (byte)Math.Clamp(Math.Round(shadowBase.A * expression.ShadowOpacityScale), 0, 255));

        resources["CuiBackgroundBrush"] = new SolidColorBrush(palette.TideBase);
        resources["CuiTextBrush"] = new SolidColorBrush(palette.Text);
        resources["CuiTextSoftBrush"] = new SolidColorBrush(palette.TextSoft);
        resources["CuiMutedBrush"] = new SolidColorBrush(palette.Muted);
        resources["CuiMuted2Brush"] = new SolidColorBrush(palette.Muted2);
        resources["CuiPanelBrush"] = new SolidColorBrush(palette.Panel);
        resources["CuiPanel2Brush"] = new SolidColorBrush(palette.Panel2);
        resources["CuiPanel3Brush"] = new SolidColorBrush(palette.Panel3);
        resources["CuiPanelHoverBrush"] = new SolidColorBrush(palette.PanelHover);
        resources["CuiLineBrush"] = new SolidColorBrush(palette.Line);
        resources["CuiLineStrongBrush"] = new SolidColorBrush(palette.LineStrong);
        resources["CuiButtonBrush"] = new SolidColorBrush(palette.Button);
        resources["CuiButtonHoverBrush"] = new SolidColorBrush(palette.ButtonHover);
        resources["CuiButtonPressedBrush"] = new SolidColorBrush(palette.ButtonPressed);
        resources["CuiFocusBrush"] = new SolidColorBrush(palette.Focus);
        resources["CuiShadowBrush"] = new SolidColorBrush(shadow);
        resources["CuiOverlaySurfaceBrush"] = new SolidColorBrush(WithAlpha(palette.Panel, isDark ? (byte)0xF2 : (byte)0xF7));
        resources["CuiInputSurfaceBrush"] = new SolidColorBrush(InputSurface(palette));
        resources["CuiSuccessBrush"] = new SolidColorBrush(Color.Parse(isDark ? "#FF76D7A0" : "#FF147A48"));
        resources["CuiWarningBrush"] = new SolidColorBrush(Color.Parse(isDark ? "#FFFFC65A" : "#FF945300"));
        resources["CuiConstructionBrush"] = new SolidColorBrush(Color.Parse("#FFFFD54A"));
        resources["CuiOnConstructionBrush"] = new SolidColorBrush(Color.Parse("#FF302300"));
        resources["CuiErrorBrush"] = new SolidColorBrush(Color.Parse(isDark ? "#FFFF7E87" : "#FFB12736"));
        resources["CuiInformationBrush"] = new SolidColorBrush(palette.AccentSecondary);
        resources["CuiAttentionBrush"] = new SolidColorBrush(palette.Attention);
        resources["CuiAttentionBorderBrush"] = new SolidColorBrush(palette.AttentionBorder);
        resources["CuiControlRadius"] = new CornerRadius(Math.Max(0d, Math.Round(CuiThemeExpression.BaseControlRadius * expression.ControlRadiusScale)));
        resources["CuiCardRadius"] = new CornerRadius(Math.Max(0d, Math.Round(CuiThemeExpression.BaseCardRadius * expression.CardRadiusScale)));
        resources["CuiPopupRadius"] = new CornerRadius(Math.Max(0d, Math.Round(CuiThemeExpression.BasePopupRadius * expression.PopupRadiusScale)));
        resources["CuiMotionDurationScale"] = settings.EffectiveMotionScale(expression.MotionDurationScale);
        resources["CuiTheme"] = palette.Theme;
        ApplyAccessibilityResources(resources, expression, settings, localization);

        var accents = palette.AccentPalette;
        ApplyAccentToResources(resources, accents);
        ApplyComponentResources(resources, palette, expression, settings);
        ApplyButtonForegroundResources(resources, palette);
        ApplyButtonRoleResources(resources, palette, settings);
        ApplyLegacyScopeAliases(resources);
    }

    private static void ApplyComponentResources(IResourceDictionary resources, CuiPalette palette, CuiThemeExpression expression, CuiAccessibilitySettings settings)
    {
        var professional = palette.Theme == CuiTheme.Professional;
        ApplyFontFamilies(resources, settings, null);
        var spacing = expression.SpacingScale * settings.DisplayScale;
        resources["CuiControlPadding"] = new Avalonia.Thickness((professional ? 12 : 14) * spacing, (professional ? 7 : 10) * spacing);
        resources["CuiControlMinHeight"] = (professional ? 34d : 40d * expression.ControlHeightScale) * settings.DisplayScale;
        // The control rhythm follows the interface scale. An ordinary control
        // receives less emphasis than its section heading.
        var standardButton = professional && !settings.HighContrast;
        resources["CuiButtonPadding"] = standardButton
            ? new Thickness(12 * spacing, 7 * spacing) : resources["CuiControlPadding"];
        resources["CuiButtonMinHeight"] = standardButton
            ? 36d * settings.DisplayScale : resources["CuiControlMinHeight"];
        resources["CuiButtonRadius"] = standardButton
            ? new CornerRadius(10 * settings.DisplayScale) : resources["CuiControlRadius"];
        resources["CuiButtonFontSize"] = (standardButton ? 13d : CuiTypography.BodySize)
            * expression.TypographyScale * settings.DisplayScale;
        resources["CuiButtonFontWeight"] = standardButton ? FontWeight.SemiBold : CuiTypography.BodyWeight;
        resources["CuiButtonVerticalContentAlignment"] = Avalonia.Layout.VerticalAlignment.Center;
        resources["CuiButtonHorizontalContentAlignment"] = Avalonia.Layout.HorizontalAlignment.Center;
        resources["CuiControlBorderWidth"] = new Thickness((settings.HighContrast ? 2 : 1) * settings.DisplayScale);
        resources["CuiButtonBorderWidth"] = new Thickness((settings.HighContrast ? 2 :
            palette.Theme is CuiTheme.Retro or CuiTheme.Cinematic ? 1 : 0) * settings.DisplayScale);
        resources["CuiControlBorderBrush"] = (professional || palette.Theme == CuiTheme.Glow) && !settings.HighContrast
            ? Brushes.Transparent : resources["CuiLineBrush"];
        resources["CuiChoiceBorderBrush"] = new SolidColorBrush(CuiContrast.EnsureForegroundContrast(palette.LineStrong, palette.Panel, 3));
        resources["CuiInputRadius"] = new CornerRadius(professional
            ? (34d * settings.DisplayScale) / 2d // default single-line control → full capsule
            : CuiThemeExpression.BaseControlRadius * expression.ControlRadiusScale * settings.DisplayScale);
        var tint = professional && !settings.HighContrast ? settings.BackgroundTint / 100d : 0;
        resources["CuiChromeMaterial"] = tint > 0
            ? new SolidColorBrush(AmbientSurface(palette.Panel, palette, .24, tint))
            : resources["CuiPanelBrush"];
        // A transparent shade filters the actual chrome below each control.
        // No screen sampling, gradients, or duplicate backdrop layers.
        resources["CuiChromeInsetBrush"] = professional && !settings.HighContrast
            ? new SolidColorBrush(WithAlpha(Colors.Black, Luminance(palette.Panel) < .35 ? (byte)26 : (byte)12))
            : Brushes.Transparent;
        var workspace = professional ? palette.TideColour : palette.TideBase;
        resources["CuiWorkspaceBrush"] = new SolidColorBrush(tint > 0
            ? AmbientSurface(workspace, palette, .09, tint) : workspace);
        var dark = Luminance(palette.Text) > Luminance(palette.Panel);
        // A scene viewport is an editing surface, not page chrome. Derive one
        // quiet neutral from the active light/dark appearance so the themed
        // workspace tint never colours geometry, grid or selection judgement;
        // high contrast keeps the palette's own extreme surface.
        resources["CuiSceneViewportBrush"] = new SolidColorBrush(settings.HighContrast ? WithAlpha(palette.TideBase, 255) :
            dark ? Color.FromRgb(0x15, 0x17, 0x1B) : Color.FromRgb(0xF5, 0xF7, 0xF9));
        // Roles share the active palette and respect the solid contrast fallback.
        resources["CuiWorkspaceMaterial"] = resources["CuiWorkspaceBrush"];
        resources["CuiShellMaterial"] = tint > 0 ? resources["CuiWorkspaceBrush"] : resources["CuiBackgroundBrush"];
        resources["CuiSurfaceMaterial"] = resources["CuiPanelBrush"];
        resources["CuiFloatingSurfaceMaterial"] = resources["CuiPanel2Brush"];
        // Popup surfaces stay layered without reading washed-out. Dark themes move the popup toward
        // the stage/panel tone; light themes use a slightly deeper neutral. Preset themes may override
        // this later with their own material/gradient contract.
        var popupTone = settings.HighContrast ? palette.Panel2
            : dark ? Blend(palette.Panel, palette.TideBase, professional ? .30 : .45)
            : Blend(palette.Panel2, palette.Text, professional ? .035 : .02);
        resources["CuiPopupSurfaceBrush"] = new SolidColorBrush(WithAlpha(popupTone, 255));
        // Distinct guaranteed-opaque semantic fallback for transparency negotiation. This is a plain
        // opaque solid brush, never the material surface (whose ISolidColorBrush.Color is Transparent);
        // TopLevel paints it only when per-pixel alpha cannot be negotiated.
        resources["CuiPopupOpaqueFallbackBrush"] = new SolidColorBrush(WithAlpha(popupTone, 255));
        var touchMenu = OperatingSystem.IsAndroid() || OperatingSystem.IsIOS();
        resources["CuiPopupPadding"] = new Thickness((touchMenu ? professional ? 9 : 8 : 6) * spacing);
        resources["CuiMenuRadius"] = professional ? new CornerRadius((touchMenu ? 20 : 14) * settings.DisplayScale) : resources["CuiPopupRadius"];
        resources["CuiMenuLabelWeight"] = FontWeight.Medium;
        resources["CuiMenuIconSize"] = 18d * settings.DisplayScale;
        resources["CuiPopupBorderBrush"] = professional && !settings.HighContrast ? Brushes.Transparent : resources["CuiLineBrush"];
        resources["CuiMenuItemPadding"] = new Thickness(10 * spacing, 7 * spacing);
        resources["CuiMenuItemBorderWidth"] = new Thickness(0);
        resources["CuiMenuItemRadius"] = new CornerRadius(8 * settings.DisplayScale);
        // A list row is a dense desktop row, not a menu command. Editor panes
        // (scene hierarchy, contents, settings) need many rows on screen; the
        // menu metrics above used to be applied to every ListBoxItem and made
        // each 25 px hierarchy row occupy nearly 40 px. The two roles are now
        // independent, and these defaults preserve the existing list rhythm for
        // every app that has not asked for a denser editor row.
        resources["CuiListRowPadding"] = resources["CuiMenuItemPadding"];
        resources["CuiListRowMinHeight"] = resources["CuiControlMinHeight"];
        resources["CuiFloatingMenuItemMinHeight"] = touchMenu
            ? (professional ? 41d : 40d * expression.ControlHeightScale) * settings.DisplayScale
            : (professional ? 33d : 34d * expression.ControlHeightScale) * settings.DisplayScale;
        resources["CuiFloatingMenuItemPadding"] = touchMenu
            ? new Thickness((professional ? 14 : 12) * spacing, 8 * spacing)
            : new Thickness(10 * spacing, 5 * spacing);
        resources["CuiMenuSelectionBrush"] = new SolidColorBrush(professional && !settings.HighContrast ? palette.PanelHover : palette.AccentSoft);
        // Canonical hover policy tokens. Interactive rows use a restrained neutral fill; buttons use
        // a neutral outline (Glow uses an accent-tinted outline) unless explicitly authored Default.
        // Professional text-only buttons use a pointer-radial reveal when fill is allowed;
        // HoverTint="Outline" always uses the theme focus/accent outline.
        resources["CuiHoverFillAlpha"] = settings.HighContrast ? .14 : .08;
        resources["CuiHoverOutlineAlpha"] = 86;
        resources["CuiHoverOutlineBrush"] = settings.HighContrast ? resources["CuiFocusBrush"]
            : palette.Theme == CuiTheme.Glow ? new SolidColorBrush(WithAlpha(palette.Accent, (byte)0x66))
            : new SolidColorBrush(Color.FromArgb(86, palette.Text.R, palette.Text.G, palette.Text.B));
        resources["CuiHoverAccentOutlineBrush"] = resources["CuiFocusBrush"];
        resources["CuiHoverTextRevealBrush"] = new SolidColorBrush(
            CuiContrast.EnsureForegroundContrast(palette.AccentSecondary, palette.Panel, 4.5));
        resources["CuiChoiceRadius"] = new CornerRadius(5 * settings.DisplayScale);
        var shadowAlpha = (byte)Math.Clamp(Math.Round((Luminance(palette.Text) > Luminance(palette.Panel) ? 110 : 42) * expression.ShadowOpacityScale), 0, 255);
        var comic = palette.Theme == CuiTheme.Cinematic;
        var popupShadow = new BoxShadow
        {
            OffsetX = comic ? 3 * settings.DisplayScale : 0,
            OffsetY = (comic ? 4 : 8) * settings.DisplayScale,
            Blur = (comic ? 0 : 24) * settings.DisplayScale,
            Spread = 0, Color = comic ? Color.Parse("#B5080C18") : Color.FromArgb(shadowAlpha, 0, 0, 0)
        };
        resources["CuiPopupShadow"] = settings.HighContrast ? new BoxShadows() : new BoxShadows(popupShadow);
        var shadowBounds = settings.HighContrast ? new Rect(0, 0, 1, 1) : popupShadow.TransformBounds(new Rect(0, 0, 1, 1));
        var shadowMargin = new Thickness(Math.Max(0, -shadowBounds.X), Math.Max(0, -shadowBounds.Y),
            Math.Max(0, shadowBounds.Right - 1), Math.Max(0, shadowBounds.Bottom - 1));
        resources["CuiPopupShadowMargin"] = shadowMargin;
        // Tooltips are transient, non-interactive reading surfaces. Keep the
        // whole shadow in the popup and the label legible over both appearances.
        var scale = settings.DisplayScale;
        // Tooltips are transient reading surfaces, not raised cards. Keep Professional dark
        // at the verified restrained lift above its panel; other dark expressions use the
        // new deeper neutral. Light and high-contrast paths stay unchanged.
        var hintSurface = settings.HighContrast ? palette.Panel
            : dark ? professional
                ? Blend(palette.Panel2, palette.Text, .035)
                : Blend(palette.Panel, Colors.Black, .12)
            : Blend(palette.Panel2, palette.Text, .015);
        resources["CuiTooltipBrush"] = new SolidColorBrush(WithAlpha(hintSurface, 255));
        resources["CuiTooltipTextBrush"] = new SolidColorBrush(CuiContrast.EnsureForegroundContrast(palette.Text, hintSurface, 7));
        resources["CuiTooltipMaxWidth"] = 332d * scale;
        resources["CuiTooltipRadius"] = new CornerRadius((palette.Theme == CuiTheme.Retro ? 4 : 8) * scale);
        resources["CuiTooltipPadding"] = new Thickness(10 * scale, 6 * scale);
        resources["CuiTooltipBorder"] = new Thickness(settings.HighContrast ? scale : 0);
        resources["CuiTooltipShadow"] = settings.HighContrast ? new BoxShadows() : new BoxShadows(new BoxShadow
        {
            OffsetY = 2 * scale, Blur = 7 * scale, Color = Color.FromArgb(dark ? (byte)70 : (byte)43, 0, 0, 0)
        });
        resources["CuiTooltipMargin"] = new Thickness(10 * scale, 8 * scale, 10 * scale, 12 * scale);

        resources["CuiPopupHorizontalOffset"] = -shadowMargin.Left;
        resources["CuiPopupVerticalOffset"] = 5 * spacing - shadowMargin.Top;
        resources["CuiSubmenuHorizontalOffset"] = 2 * spacing - shadowMargin.Left;
        resources["CuiSubmenuVerticalOffset"] = -shadowMargin.Top;
        resources["CuiDisabledOpacity"] = settings.HighContrast ? .7d : .5d;
        // Attention is a filled-surface role, not an error outline. Derive the
        // outline from its existing semantic border and ensure it remains
        // discernible against the actual field in light and dark appearances.
        resources["CuiValidationBrush"] = new SolidColorBrush(CuiContrast.EnsureForegroundContrast(
            palette.AttentionBorder, InputSurface(palette), 4.5));
        resources["CuiChoiceSize"] = 22d * settings.DisplayScale;
        resources["CuiThumbSize"] = 20d * settings.DisplayScale;
        resources["CuiScrollBarSize"] = 12d * settings.DisplayScale;
        resources["CuiScrollThumbThickness"] = (settings.HighContrast ? 12d : 6d) * settings.DisplayScale;
        resources["CuiTransparentBrush"] = Brushes.Transparent;
        resources["CuiScrollThumbBrush"] = new SolidColorBrush(settings.HighContrast
            ? palette.Muted
            : WithAlpha(palette.Muted, dark ? (byte)0x66 : (byte)0x75));
        resources["CuiScrollThumbHoverBrush"] = new SolidColorBrush(settings.HighContrast
            ? palette.TextSoft
            : WithAlpha(palette.TextSoft, (byte)0xB8));
        resources["CuiScrollThumbPressedBrush"] = new SolidColorBrush(palette.Text);
        resources["CuiScrollThumbRadius"] = new CornerRadius(6 * settings.DisplayScale);
        resources["CuiThumbRadius"] = new CornerRadius(10 * settings.DisplayScale);
        // Switch primitive: a themed rail, hover feedback and thumb. The checked rail reuses the
        // shared accent so per-app accent overrides apply to on-states without extra palette work.
        var switchTrack = WithAlpha(palette.LineStrong, dark ? (byte)0x59 : (byte)0x47);
        resources["CuiSwitchWidth"] = 40d * settings.DisplayScale;
        resources["CuiSwitchHeight"] = 22d * settings.DisplayScale;
        resources["CuiSwitchThumbSize"] = 18d * settings.DisplayScale;
        resources["CuiSwitchPad"] = 3d * settings.DisplayScale;
        resources["CuiSwitchVPad"] = 2d * settings.DisplayScale;
        resources["CuiSwitchTrackRadius"] = new CornerRadius(11d * settings.DisplayScale);
        resources["CuiSwitchThumbRadius"] = new CornerRadius(9d * settings.DisplayScale);
        resources["CuiSwitchTrackBrush"] = new SolidColorBrush(switchTrack);
        resources["CuiSwitchHoverBrush"] = new SolidColorBrush(WithAlpha(palette.LineStrong, dark ? (byte)0x73 : (byte)0x61));
        resources["CuiSwitchThumbBrush"] = new SolidColorBrush(Color.Parse("#FFFFFFFF"));
        // Slider rail: a fixed-height decorative rail, fully rounded at half its own height.
        // The visual rail is independent of the thumb and draggable hit area.
        var railHeight = (professional && !settings.HighContrast ? 8d : 24d) * settings.DisplayScale;
        var unusedRail = Blend(palette.Panel, palette.Text, settings.HighContrast ? .45 : .23);
        // Use a clean white circular thumb framed by the accent edge in standard modes;
        // reserve pure-black contrast switching for high-contrast accessibility mode.
        double ThumbContrast(Color ink) => Math.Min(CuiContrast.Ratio(ink, palette.Accent), CuiContrast.Ratio(ink, unusedRail));
        var thumbInk = settings.HighContrast
            ? (ThumbContrast(Colors.White) >= ThumbContrast(Colors.Black) ? Colors.White : Colors.Black)
            : Colors.White;
        resources["CuiSliderThumbBrush"] = new SolidColorBrush(thumbInk);
        resources["CuiSliderThumbEdgeBrush"] = new SolidColorBrush(palette.Accent);
        resources["CuiSliderTrackBrush"] = new SolidColorBrush(unusedRail);
        resources["CuiSpectrumBaseColor"] = palette.Accent;
        resources["CuiSpectrumThumbSize"] = 28d * settings.DisplayScale;
        resources["CuiSpectrumThumbRadius"] = new CornerRadius(14d * settings.DisplayScale);
        resources["CuiSpectrumEdgeBrush"] = new SolidColorBrush(settings.HighContrast ? palette.Text : WithAlpha(palette.Text, dark ? (byte)0 : (byte)34));
        resources["CuiSpectrumEdgeWidth"] = new Thickness(settings.HighContrast ? 2 : 1);
        resources["CuiRailHeight"] = railHeight;
        resources["CuiRailRadius"] = new CornerRadius(railHeight / 2);
        // Progress primitive: read-only determinate rail. The fill reuses CuiAccentBrush. Its track
        // radius is set by the template from the actual bar height so the ends are always full-round,
        // proportionate to each bar's real height (independent of the slider rail).
        resources["CuiProgressTrackBrush"] = new SolidColorBrush(WithAlpha(palette.LineStrong, (byte)0x50));
        resources["CuiProgressTrackRadius"] = new CornerRadius(6d * settings.DisplayScale);
        resources["CuiSpinnerButtonWidth"] = 24d * settings.DisplayScale;
        resources["CuiSpinnerButtonHeight"] = 17d * settings.DisplayScale;
        resources["CuiShellBrush"] = new SolidColorBrush(palette.TideBase);
        resources["CuiSelectionBrush"] = new SolidColorBrush(palette.AccentSoft);
        // Selected-toggle foreground ink, contrast-ensured against the actual
        // (possibly translucent) selection fill composited over the panel.
        // AccentSoft can be a dark surface hue (e.g. Bubble Light) where the
        // plain text ink would be unreadable.
        resources["CuiSelectionForegroundBrush"] = new SolidColorBrush(
            CuiContrast.EnsureForegroundContrast(palette.Text,
                Blend(palette.Panel, palette.AccentSoft, palette.AccentSoft.A / 255d), 4.5));
        ApplyTextSelectionResources(resources, palette.Accent, palette.Panel, palette.Text, settings.HighContrast);
        resources["CuiSelectionIndicatorBrush"] = new SolidColorBrush(palette.Accent);
        resources["CuiSelectionIndicatorRadius"] = new CornerRadius(2);
        resources["CuiSurfaceShadow"] = new BoxShadows();
        resources["CuiSurfaceRimThickness"] = new Thickness(0);
        resources["CuiSurfaceRimBrush"] = Brushes.Transparent;
        resources["CuiChromeOverlayMaterial"] = resources["CuiChromeMaterial"];
        resources["CuiPageCanvasBrush"] = resources["CuiWorkspaceMaterial"];
        CuiPresetSurfaceResources.Apply(resources, palette, settings);
        ApplyGlowSurfaceResources(resources, palette, settings);
        ApplyPopupRowSurface(resources, settings);
        ApplyApplicationSurfaceRoles(resources);
        CuiPresetSurfaceResources.ApplyNavigationSelection(resources, palette, settings.HighContrast);
    }

    internal static void ApplyTextSelectionResources(
        IResourceDictionary resources,
        Color accent,
        Color panel,
        Color text,
        bool highContrast)
    {
        var dark = Luminance(text) > Luminance(panel);
        var selection = highContrast
            ? WithAlpha(accent, 255)
            : Blend(panel, accent, dark ? 0.44 : 0.30);
        resources["CuiTextSelectionBrush"] = new SolidColorBrush(selection);
        resources["CuiTextSelectionForegroundBrush"] = new SolidColorBrush(
            CuiContrast.EnsureForegroundContrast(text, selection, 4.5));
    }

    // Nested rows read as a small lift from the popup itself. Keep them distinct
    // from base panels and bound the lift by the actual secondary text contrast.
    internal static void ApplyPopupRowSurface(IResourceDictionary resources, CuiAccessibilitySettings settings)
    {
        var panel = resources["CuiPanelBrush"];
        resources["CuiPopupRowBrush"] = panel;
        if (settings.HighContrast || resources["CuiTextBrush"] is not ISolidColorBrush foreground ||
            resources["CuiTextSoftBrush"] is not ISolidColorBrush description) return;
        var surface = resources["CuiPopupSurfaceBrush"] as ISolidColorBrush
            ?? resources["CuiPanel2Brush"] as ISolidColorBrush;
        if (surface is null) return;
        var background = WithAlpha(surface.Color, 255);
        var dark = Luminance(foreground.Color) > Luminance(background);
        var lift = dark ? .065 : .045;
        while (lift > .002)
        {
            var row = Blend(background, foreground.Color, lift);
            if (CuiContrast.Ratio(foreground.Color, row) >= 4.5 && CuiContrast.Ratio(description.Color, row) >= 4.5)
            {
                resources["CuiPopupRowBrush"] = new SolidColorBrush(row);
                return;
            }
            lift /= 2;
        }
    }

    // Use the resolved underlying workspace and its active surface colour. This
    // keeps the same material on software renderers and never samples other apps.
    private static Color AmbientSurface(Color plane, CuiPalette palette, double ceiling, double intensity)
    {
        var source = Blend(palette.TideColour, palette.SurfaceAccent ?? palette.Accent, .80);
        // Set a readable upper bound first, so the slider changes colour monotonically.
        for (var weight = ceiling; weight > .001; weight *= .80)
        {
            var candidate = Blend(plane, source, weight);
            if (CuiContrast.Ratio(palette.Text, candidate) >= 4.5 &&
                CuiContrast.Ratio(palette.TextSoft, candidate) >= 4.5)
                return Blend(plane, candidate, intensity);
        }
        return plane;
    }

    internal static void ApplyApplicationSurfaceRoles(IResourceDictionary resources)
    {
        resources["CuiSearchSurfaceBrush"] = resources["CuiPanelBrush"];
        resources["CuiNavigationSelectionBrush"] = resources["CuiSelectionBrush"];
        resources["CuiNavigationSelectionForegroundBrush"] = resources["CuiSelectionForegroundBrush"];
    }

    private static void ApplyGlowSurfaceResources(IResourceDictionary resources, CuiPalette palette, CuiAccessibilitySettings settings)
    {
        if (palette.Theme != CuiTheme.Glow || settings.HighContrast) return;
        // Surface roles carry Glow's visible tonal gradients. Keep the solid
        // palette tokens as contrast/document-colour anchors; a surface does
        // not become a primary action and no outline or effect is introduced.
        var accent = palette.SurfaceAccent ?? palette.Accent;
        var secondary = palette.SurfaceAccent is { } tint ? Blend(tint, Colors.White, .22) : palette.AccentSecondary;
        var dark = Luminance(palette.Text) > Luminance(palette.Panel);
        var panel = WithAlpha(palette.Panel, 255);
        if (palette.GlowField is { } referenceField)
        {
            resources["CuiWorkspaceBrush"] = referenceField;
            resources["CuiShellMaterial"] = referenceField;
            resources["CuiWorkspaceMaterial"] = referenceField;
            resources["CuiChromeMaterial"] = dark ? Brushes.Transparent : new CuiMaterialBrush(palette.TideBase, .42, 18);
            resources["CuiSurfaceMaterial"] = new SolidColorBrush(WithAlpha(panel, 0xE0));
            resources["CuiFloatingSurfaceMaterial"] = new SolidColorBrush(panel);
            resources["CuiPopupSurfaceBrush"] = new SolidColorBrush(panel);
            resources["CuiPopupOpaqueFallbackBrush"] = new SolidColorBrush(panel);
            return;
        }
        if (dark)
        {
            // Atlas v5 uses one quiet field behind transparent host/sidebar chrome.
            // The source field starts at .08 lightness beside the .09 background;
            // retain that ratio after accessibility adjustments without re-saturating it.
            var top = Blend(palette.TideBase, Colors.Black, 1d / 9d);
            var bottom = palette.TideColour;
            var field = new CuiGlowFieldBrush(top, bottom, bottom);
            resources["CuiWorkspaceBrush"] = field;
            resources["CuiShellMaterial"] = field;
            resources["CuiWorkspaceMaterial"] = field;
            resources["CuiChromeMaterial"] = Brushes.Transparent;
            resources["CuiSurfaceMaterial"] = new SolidColorBrush(WithAlpha(panel, 0xE0));
            resources["CuiFloatingSurfaceMaterial"] = new SolidColorBrush(panel);
            resources["CuiPopupSurfaceBrush"] = new SolidColorBrush(panel);
            resources["CuiPopupOpaqueFallbackBrush"] = new SolidColorBrush(panel);
            return;
        }
        // The old ramp started from the almost-black shell independently of the
        // page. On a full workspace it left a black sidebar beside a purple card.
        // Share the page's tonal ramp and lower it only slightly for its backing
        // workspace; a transparent sidebar then paints that same continuous field.
        var page = new CuiAccentGradient(
            dark ? palette.Panel : Readable(Blend(panel, accent, .08)),
            dark ? palette.TideColour : Readable(Blend(panel, accent, .15)),
            dark ? Readable(Blend(palette.TideColour, palette.Accent, .27)) : Readable(Blend(panel, secondary, .24)),
            new RelativePoint(0, 0, RelativeUnit.Relative),
            new RelativePoint(1, 1, RelativeUnit.Relative));
        var backing = dark ? .08 : .025;
        var workspace = CreateGradientBrush(page with {
            Start = Blend(page.Start, Colors.Black, backing),
            Middle = Blend(page.Middle, Colors.Black, backing),
            End = Blend(page.End, Colors.Black, backing)
        });
        resources["CuiWorkspaceBrush"] = workspace;
        resources["CuiShellMaterial"] = workspace;
        resources["CuiWorkspaceMaterial"] = workspace;
        resources["CuiSurfaceMaterial"] = CreateGradientBrush(page);
        resources["CuiFloatingSurfaceMaterial"] = CreateGradientBrush(page with {
            Start = Readable(Blend(page.Start, secondary, dark ? .10 : .06)),
            Middle = Readable(Blend(page.Middle, secondary, dark ? .16 : .10)),
            End = Readable(Blend(page.End, secondary, dark ? .20 : .12))
        });

        Color Readable(Color colour)
        {
            // A white/yellow custom anchor must still support ordinary secondary
            // text. Keep the chosen hue and constrain only its tonal strength.
            if (CuiContrast.Ratio(palette.TextSoft, colour) >= 4.5) return colour;
            var target = dark ? Colors.Black : Colors.White;
            var low = 0d; var high = 1d;
            for (var index = 0; index < 16; index++)
            {
                var middle = (low + high) / 2;
                if (CuiContrast.Ratio(palette.TextSoft, Blend(colour, target, middle)) >= 4.5) high = middle;
                else low = middle;
            }
            return Blend(colour, target, high);
        }
    }

    private static Color InputSurface(CuiPalette palette) =>
        palette.Theme switch
        {
            // Keep interactive fields and dropdowns visually distinct from the
            // Professional workspace background without looking heavy in Light mode.
            CuiTheme.Professional => Luminance(palette.Panel) >= 0.35
                ? Blend(Colors.White, palette.Panel2, .42)
                : palette.Panel2,
            CuiTheme.Glow => palette.Panel3,
            _ => palette.Button
        };

    // Ordinary navigation and tools stay quiet. Accent roles are an explicit
    // action hierarchy, shared by global and descendant theme dictionaries.
    private static void ApplyButtonRoleResources(IResourceDictionary resources, CuiPalette palette, CuiAccessibilitySettings settings)
    {
        var glow = palette.Theme == CuiTheme.Glow && !settings.HighContrast;
        if (glow)
        {
            resources["CuiButtonBrush"] = new SolidColorBrush(palette.Panel);
            resources["CuiButtonHoverBrush"] = new SolidColorBrush(palette.PanelHover);
            resources["CuiButtonPressedBrush"] = new SolidColorBrush(palette.Panel3);
            foreach (var state in new[] { "", "Hover", "Pressed" })
                resources[$"CuiButton{state}ForegroundBrush"] = resources["CuiTextBrush"];
            // The third tier is a dark accent surface, rather than another
            // bright primary pill. Its label keeps a softer accent identity.
            var accent = palette.AccentPalette.Tertiary;
            resources["CuiAccentTertiaryBrush"] = CreateGradientBrush(new(
                Blend(palette.Panel, accent.Start, .18),
                Blend(palette.Panel, accent.Middle, .22),
                Blend(palette.Panel, accent.End, .18), accent.StartPoint, accent.EndPoint));
        }
        var glowPrimary = ReadableActionGradient(palette.AccentPalette.Primary, 5.5);
        var glowSecondary = ReadableActionGradient(Shift(glowPrimary, Colors.White, .12));
        foreach (var role in new[] { "Primary", "Secondary", "Tertiary" })
        {
            var softInk = palette.AccentSecondary;
            if (role == "Tertiary" && glow && resources["CuiAccentTertiaryBrush"] is IGradientBrush subdued)
                foreach (var stop in subdued.GradientStops)
                    softInk = CuiContrast.EnsureForegroundContrast(softInk, stop.Color, 4.5);
            resources[$"CuiAccent{role}ForegroundBrush"] = role == "Tertiary" && glow
                ? new SolidColorBrush(softInk) : glow ? Brushes.White : resources["CuiAccentForegroundBrush"];
            resources[$"CuiAccent{role}HoverForegroundBrush"] = glow ? Brushes.White : resources["CuiAccentForegroundBrush"];
            resources[$"CuiAccent{role}PressedForegroundBrush"] = glow ? Brushes.White : resources["CuiAccentForegroundBrush"];
            var gradient = role switch
            {
                "Primary" => glow ? glowPrimary : palette.AccentPalette.Primary,
                "Secondary" => glow ? glowSecondary : palette.AccentPalette.Secondary,
                _ => palette.AccentPalette.Tertiary
            };
            if (glow)
            {
                // Keep the requested white action label readable for bright
                // user accents too; custom authored fills are applied later.
                resources[$"CuiAccent{role}HoverBrush"] = CreateGradientBrush(ReadableActionGradient(
                    role == "Tertiary" ? Shift(gradient, palette.AccentSecondary, .70) : Shift(gradient, Colors.White, .08)));
                if (role != "Tertiary") resources[$"CuiAccent{role}Brush"] = CreateGradientBrush(ReadableActionGradient(gradient));
            }
            resources[$"CuiAccent{role}PressedBrush"] = CreateGradientBrush(glow
                ? ReadableActionGradient(Shift(gradient, Colors.White, .12))
                : Shift(gradient, palette.AccentStrong, .18));
            // Playful's generated action tiers can cross the contrast boundary
            // independently of the base accent (including hover and pressed).
            // Resolve the ink against the actual state fill, not AccentInk alone.
            // Custom authored materials are applied after this preset stage.
            if (palette.Theme == CuiTheme.Playful && !settings.HighContrast)
                foreach (var state in new[] { "", "Hover", "Pressed" })
                    ApplyPlayfulActionInk(resources, role, state, palette.AccentInk);
            if (settings.HighContrast)
                foreach (var state in new[] { "", "Hover", "Pressed" })
                {
                    resources[$"CuiAccent{role}{state}Brush"] = resources["CuiPanelBrush"];
                    resources[$"CuiAccent{role}{state}ForegroundBrush"] = resources["CuiTextBrush"];
                }
            // Both global and scoped resources publish the same accent colours.
            var colour = gradient.Middle;
            resources[$"CuiAccent{role}GlowColor"] = WithAlpha(colour, 0x70);
            resources[$"HavenAccent{role}GlowColor"] = resources[$"CuiAccent{role}GlowColor"];
            resources[$"CuiAccent{role}HoverEffect"] = glow && !settings.ReduceMotion
                ? new DropShadowEffect { Color = colour, BlurRadius = 14, Opacity = .3, OffsetX = 0, OffsetY = 0 }
                : null;
        }
        var comic = palette.Theme == CuiTheme.Cinematic && !settings.HighContrast;
        var disabledSurface = Blend(palette.Panel, palette.Muted, .2);
        var disabledForeground = CuiContrast.EnsureForegroundContrast(palette.TextSoft, disabledSurface, 4.5);
        resources["CuiComicDisabledBrush"] = comic ? new SolidColorBrush(disabledSurface) : null;
        resources["CuiComicDisabledForegroundBrush"] = comic
            ? new SolidColorBrush(disabledForeground) : null;
        // Give disabled Primary pills in Professional/Glow/etc. a calm neutral surface
        // with >= 4.5:1 text contrast instead of dimming bright accent blue at 0.5 opacity.
        var neutralDisabledSurface = Blend(palette.Panel2, palette.Muted, .16);
        resources["CuiDisabledPrimaryBrush"] = !settings.HighContrast
            ? new SolidColorBrush(neutralDisabledSurface) : null;
        resources["CuiDisabledPrimaryForegroundBrush"] = !settings.HighContrast
            ? new SolidColorBrush(CuiContrast.EnsureForegroundContrast(palette.TextSoft, neutralDisabledSurface, 4.5)) : null;
        var actionBase = Color.Parse("#FF0B0D18");
        BoxShadows ActionBase(double offset) => comic
            ? new BoxShadows(new BoxShadow { OffsetX = Math.Max(1, offset - 2) * settings.DisplayScale, OffsetY = Math.Max(1, offset - 1) * settings.DisplayScale, Blur = 0, Color = actionBase })
            : new BoxShadows();
        resources["CuiComicPrimaryShadow"] = ActionBase(4);
        resources["CuiComicPrimaryHoverShadow"] = ActionBase(5);
        resources["CuiComicPrimaryPressedShadow"] = ActionBase(1);
        if (comic)
        {
            var primaryInk = palette.AccentInk;
            var secondaryInk = CuiContrast.EnsureForegroundContrast(palette.AccentSecondary, palette.Panel2, 4.5);
            foreach (var (state, fill, secondary) in new (string, Color, Color)[]
            {
                ("", palette.Accent, palette.Button),
                ("Hover", Blend(palette.Accent, primaryInk, .06), palette.ButtonHover),
                ("Pressed", Blend(palette.Accent, primaryInk, .14), palette.ButtonPressed)
            })
            {
                resources[$"CuiAccentPrimary{state}Brush"] = new SolidColorBrush(fill);
                resources[$"CuiAccentPrimary{state}ForegroundBrush"] = new SolidColorBrush(
                    CuiContrast.EnsureForegroundContrast(primaryInk, fill, 4.5));
                resources[$"CuiAccentSecondary{state}Brush"] = new SolidColorBrush(secondary);
                resources[$"CuiAccentSecondary{state}ForegroundBrush"] = new SolidColorBrush(
                    CuiContrast.EnsureForegroundContrast(secondaryInk, secondary, 4.5));
                resources[$"CuiAccentTertiary{state}Brush"] = new SolidColorBrush(Blend(secondary, palette.Panel2, .42));
                resources[$"CuiAccentTertiary{state}ForegroundBrush"] = resources["CuiTextBrush"];
            }
        }
        resources["CuiAccentTextBrush"] = Brushes.Transparent;
        resources["CuiAccentTextHoverBrush"] = Brushes.Transparent;
        resources["CuiAccentTextPressedBrush"] = Brushes.Transparent;
        resources["CuiAccentTextForegroundBrush"] = settings.HighContrast ? resources["CuiTextBrush"]
            : new SolidColorBrush(CuiContrast.EnsureForegroundContrast(palette.AccentSecondary, palette.Panel, 4.5));
        resources["CuiAccentTextHoverForegroundBrush"] = settings.HighContrast ? resources["CuiTextBrush"]
            : new SolidColorBrush(CuiContrast.EnsureForegroundContrast(palette.Accent, palette.Panel, 4.5));
        resources["CuiAccentTextPressedForegroundBrush"] = resources["CuiAccentTextHoverForegroundBrush"];
        var negative = CuiAccentGradient.Horizontal(Color.Parse("#CF2537"), Color.Parse("#C82132"), Color.Parse("#A91629"));
        resources["CuiAccentNegativeBrush"] = CreateGradientBrush(negative);
        resources["CuiAccentNegativeHoverBrush"] = CreateGradientBrush(ReadableActionGradient(Shift(negative, Color.Parse("#F54758"), .28)));
        resources["CuiAccentNegativePressedBrush"] = CreateGradientBrush(ReadableActionGradient(Shift(negative, Color.Parse("#F54758"), .4)));
        foreach (var state in new[] { "", "Hover", "Pressed" })
        {
            resources[$"CuiAccentNegative{state}ForegroundBrush"] = settings.HighContrast ? resources["CuiTextBrush"] : Brushes.White;
            if (settings.HighContrast) resources[$"CuiAccentNegative{state}Brush"] = resources["CuiPanelBrush"];
        }
        resources["CuiAccentNegativeHoverEffect"] = glow && !settings.ReduceMotion
            ? new DropShadowEffect { Color = negative.Middle, BlurRadius = 14, Opacity = .3, OffsetX = 0, OffsetY = 0 }
            : null;
        if (palette.Theme == CuiTheme.Professional && !settings.HighContrast)
            ApplyProfessionalActions(resources, palette);

        resources["CuiButtonMotionDuration"] = TimeSpan.FromMilliseconds(
            palette.Theme == CuiTheme.Professional
                ? 155 * settings.EffectiveMotionScale(1)
                : 180 * settings.EffectiveMotionScale(CuiThemeCatalog.Resolve(palette.Theme).MotionDurationScale));
    }

    private static void ApplyProfessionalActions(IResourceDictionary resources, CuiPalette palette)
    {
        var hue = palette.Accent.ToHsl();
        var dark = Luminance(palette.Panel) < .35;
        var saturation = Math.Min(1, hue.S * 1.18);
        var level = dark ? .39 : .36;
        Color Tone(double lightness, double contrast) =>
            CuiContrast.EnsureForegroundContrast(new HslColor(1, hue.H, saturation, lightness).ToRgb(), Colors.White, contrast);

        // Bold flat tiers. Each step gets brighter on hover while retaining
        // white ink, including pale, yellow and custom accent choices.
        var primary = Tone(level, dark ? 5.6 : 6);
        var secondary = Tone(level * .75, 8.8);
        var tertiary = Tone(level * .48, 12);
        var hover = Tone(level * 1.2, 4.75);
        var pressed = Tone(level * 1.3, 4.5);
        foreach (var (role, normal, over, down) in new[]
        {
            ("Primary", primary, hover, pressed),
            ("Secondary", secondary, primary, hover),
            ("Tertiary", tertiary, secondary, primary),
            ("Negative", Color.Parse("#BC080C"), Color.Parse("#D9131C"), Color.Parse("#E61C23"))
        })
        {
            foreach (var (state, colour) in new[] { ("", normal), ("Hover", over), ("Pressed", down) })
            {
                var fill = CuiContrast.EnsureForegroundContrast(colour, Colors.White, 4.5);
                resources[$"CuiAccent{role}{state}Brush"] = new SolidColorBrush(fill);
                resources[$"CuiAccent{role}{state}ForegroundBrush"] = Brushes.White;
            }
        }
        var ink = CuiContrast.EnsureForegroundContrast(
            new HslColor(1, hue.H, saturation, dark ? .65 : .34).ToRgb(), palette.Panel2, 4.5);
        var bright = CuiContrast.EnsureForegroundContrast(
            new HslColor(1, hue.H, saturation, dark ? .76 : .28).ToRgb(), palette.Panel2, 5);
        resources["CuiAccentTextForegroundBrush"] = new SolidColorBrush(ink);
        resources["CuiAccentTextHoverForegroundBrush"] = new SolidColorBrush(bright);
        resources["CuiAccentTextPressedForegroundBrush"] = new SolidColorBrush(bright);
        resources["CuiAccentTextPressedBrush"] = new SolidColorBrush(WithAlpha(ink, 28));
        resources["CuiAccentBrush"] = resources["CuiAccentPrimaryBrush"];
        resources["CuiAccentPrimaryColor"] = primary;
        resources["CuiAccentSecondaryColor"] = secondary;
        resources["CuiAccentTertiaryColor"] = tertiary;
        resources["CuiSelectionIndicatorBrush"] = resources["CuiAccentPrimaryBrush"];
        resources["CuiAccentPressedBrush"] = resources["CuiAccentPrimaryPressedBrush"];
        resources["PrimaryBrush"] = resources["CuiAccentPrimaryBrush"];
        resources["CuiAccentForegroundBrush"] = Brushes.White;
        resources["CuiAccentInkBrush"] = Brushes.White;
        resources["CuiAccentSoftBrush"] = new SolidColorBrush(palette.AccentSoft);
        // Selected controls carry the same unmuted action and matching ink
        // as the current tab. Unselected panels retain the reading palette.
        resources["CuiSelectionBrush"] = resources["CuiAccentPrimaryBrush"];
        resources["CuiSelectionForegroundBrush"] = resources["CuiAccentPrimaryForegroundBrush"];
        var accentPanel = resources["CuiPanelBrush"] is ISolidColorBrush panelBrush ? panelBrush.Color : palette.Panel;
        var accentText = resources["CuiTextBrush"] is ISolidColorBrush textBrush ? textBrush.Color : palette.Text;
        ApplyTextSelectionResources(resources, primary, accentPanel, accentText, highContrast: false);
        resources["CuiSliderThumbEdgeBrush"] = resources["CuiAccentPrimaryBrush"];
        ApplyApplicationSurfaceRoles(resources);
        // Navigation selections (sidebars, category trees, segmented drawers) use the
        // calmer secondary accent tier so active destinations stay unmistakably accented
        // without competing with the brighter primary accent on tabs and primary CTAs.
        resources["CuiNavigationSelectionBrush"] = resources["CuiAccentSecondaryBrush"];
        resources["CuiNavigationSelectionForegroundBrush"] = resources["CuiAccentSecondaryForegroundBrush"];
        CuiPresetSurfaceResources.ApplyNavigationSelection(resources, palette, highContrast: false);
    }

    private static void ApplyPlayfulActionInk(IResourceDictionary resources, string role, string state, Color preferred)
    {
        var key = $"CuiAccent{role}{state}Brush";
        // Playful preset fills are opaque, generated linear gradients. Do not
        // rewrite translucent/custom materials or authored content.
        if (resources[key] is not LinearGradientBrush gradient || gradient.GradientStops.Count == 0
            || gradient.Opacity != 1 || gradient.GradientStops.Any(stop => stop.Color.A != 255)) return;
        var stops = gradient.GradientStops.OrderBy(stop => stop.Offset).Select(stop => stop.Color).ToArray();
        const double minimum = 4.5;
        // Channel-wise extrema bound every RGB-interpolated segment. A stop-only
        // black-ink check can miss an interior luminance minimum.
        var samples = new List<Color>(stops);
        for (var i = 1; i < stops.Length; i++)
        {
            var a = stops[i - 1]; var b = stops[i];
            samples.Add(Color.FromRgb(Math.Min(a.R, b.R), Math.Min(a.G, b.G), Math.Min(a.B, b.B)));
            samples.Add(Color.FromRgb(Math.Max(a.R, b.R), Math.Max(a.G, b.G), Math.Max(a.B, b.B)));
        }
        double Worst(Color ink) => samples.Min(fill => CuiContrast.Ratio(ink, fill));
        // White needs only the stops: relative luminance is convex under RGB
        // interpolation and cannot exceed both endpoints. For black/other inks
        // use the conservative segment bounds above.
        double WhiteWorst() => stops.Min(fill => CuiContrast.Ratio(Colors.White, fill));
        var ink = preferred == Colors.White ? WhiteWorst() : Worst(preferred);
        Color selected;
        if (preferred.A == 255 && ink >= minimum) selected = preferred;
        else if (WhiteWorst() >= minimum) selected = Colors.White;
        else if (Worst(Colors.Black) >= minimum) selected = Colors.Black;
        else
        {
            // Neither uniform ink can be guaranteed over this generated ramp.
            // Keep its geometry and hue direction; darken only stops which fail
            // white ink, with modest headroom for raster rounding. This does
            // not change the saved accent or non-action material roles.
            selected = Colors.White;
            var corrected = new LinearGradientBrush { StartPoint = gradient.StartPoint, EndPoint = gradient.EndPoint };
            foreach (var stop in gradient.GradientStops)
                corrected.GradientStops.Add(new GradientStop(
                    CuiContrast.EnsureForegroundContrast(stop.Color, selected, 4.6), stop.Offset));
            resources[key] = corrected;
        }
        resources[$"CuiAccent{role}{state}ForegroundBrush"] = new SolidColorBrush(selected);
    }

    private static CuiAccentGradient ReadableActionGradient(CuiAccentGradient gradient, double minimumRatio = 4.5) => gradient with
    {
        Start = CuiContrast.EnsureForegroundContrast(gradient.Start, Colors.White, minimumRatio),
        Middle = CuiContrast.EnsureForegroundContrast(gradient.Middle, Colors.White, minimumRatio),
        End = CuiContrast.EnsureForegroundContrast(gradient.End, Colors.White, minimumRatio)
    };

    private static void ApplyButtonForegroundResources(IResourceDictionary resources, CuiPalette palette)
    {
        // Alias the SAME text/accent brush, without introducing another colour
        // or modifying the palette's button surfaces or accent components.
        foreach (var (key, color) in new (string, Color)[]
        {
            ("CuiButtonForegroundBrush", palette.ButtonForeground),
            ("CuiButtonHoverForegroundBrush", palette.ButtonHoverForeground),
            ("CuiButtonPressedForegroundBrush", palette.ButtonPressedForeground)
        })
            resources[key] = resources[color == palette.Text ? "CuiTextBrush" : "CuiAccentInkBrush"];
        CuiPresetSurfaceResources.ApplyForeground(resources, palette);
        resources["HavenButtonForegroundBrush"] = resources["CuiButtonForegroundBrush"];
        resources["HavenButtonHoverForegroundBrush"] = resources["CuiButtonHoverForegroundBrush"];
        resources["HavenButtonPressedForegroundBrush"] = resources["CuiButtonPressedForegroundBrush"];
    }

    // Existing Haven primitive styles must resolve this SAME scoped palette,
    // rather than escaping to the application's bootstrap appearance.
    private static void ApplyLegacyScopeAliases(IResourceDictionary resources)
    {
        foreach (var (legacy, semantic) in new (string, string)[]
        {
            ("HavenBackgroundBrush", "CuiBackgroundBrush"),
            ("HavenBackgroundPrimaryBrush", "CuiBackgroundBrush"),
            ("HavenBackgroundSecondaryBrush", "CuiPanel2Brush"),
            ("HavenBackgroundElevatedBrush", "CuiPanelBrush"),
            ("HavenInputSurfaceBrush", "CuiInputSurfaceBrush"),
            ("HavenStateHoverBrush", "CuiButtonHoverBrush"),
            ("HavenStatePressedBrush", "CuiButtonPressedBrush"),
            ("HavenStateSelectedBrush", "CuiSelectionBrush"),
            ("HavenAttentionBrush", "CuiAttentionBrush"),
            ("HavenAttentionBorderBrush", "CuiAttentionBorderBrush"),
            ("HavenAccentForegroundBrush", "CuiAccentForegroundBrush"),
            ("HavenAccentPrimaryForegroundBrush", "CuiAccentPrimaryForegroundBrush"),
            ("HavenAccentSecondaryForegroundBrush", "CuiAccentSecondaryForegroundBrush"),
            ("HavenAccentTertiaryForegroundBrush", "CuiAccentTertiaryForegroundBrush"),
            ("HavenAccentNegativeForegroundBrush", "CuiAccentNegativeForegroundBrush"),
            ("HavenTextBrush", "CuiTextBrush"), ("HavenTextSoftBrush", "CuiTextSoftBrush"),
            ("HavenTextPrimaryBrush", "CuiTextBrush"), ("HavenTextSecondaryBrush", "CuiTextSoftBrush"),
            ("HavenTextMutedBrush", "CuiMutedBrush"), ("HavenBorderSubtleBrush", "CuiLineBrush"),
            ("HavenCardSurfaceBrush", "CuiPanelBrush"), ("HavenOverlaySurfaceBrush", "CuiOverlaySurfaceBrush"),
            ("HavenButtonTextPrimaryBrush", "CuiButtonForegroundBrush"), ("HavenButtonTextSecondaryBrush", "CuiTextSoftBrush"),
            ("HavenShadowBrush", "CuiShadowBrush"),
            ("HavenMutedBrush", "CuiMutedBrush"), ("HavenMuted2Brush", "CuiMuted2Brush"),
            ("HavenPanelBrush", "CuiPanelBrush"), ("HavenElevatedBrush", "CuiPanelBrush"),
            ("HavenPanel2Brush", "CuiPanel2Brush"), ("HavenPanel3Brush", "CuiPanel3Brush"),
            ("HavenPanelHoverBrush", "CuiPanelHoverBrush"),
            ("HavenLineBrush", "CuiLineBrush"), ("HavenLineStrongBrush", "CuiLineStrongBrush"),
            ("HavenButtonBrush", "CuiButtonBrush"), ("HavenButtonHoverBrush", "CuiButtonHoverBrush"),
            ("HavenButtonPressedBrush", "CuiButtonPressedBrush"), ("HavenFocusBrush", "CuiFocusBrush"),
            ("HavenButtonForegroundBrush", "CuiButtonForegroundBrush"),
            ("HavenButtonHoverForegroundBrush", "CuiButtonHoverForegroundBrush"),
            ("HavenButtonPressedForegroundBrush", "CuiButtonPressedForegroundBrush"),
            ("HavenAccentBrush", "CuiAccentBrush"), ("HavenAccentPrimaryBrush", "CuiAccentPrimaryBrush"),
            ("HavenAccentSecondaryBrush", "CuiAccentSecondaryBrush"),
            ("HavenAccentTertiaryBrush", "CuiAccentTertiaryBrush"),
            ("HavenAccentPrimaryHoverBrush", "CuiAccentPrimaryHoverBrush"),
            ("HavenAccentSecondaryHoverBrush", "CuiAccentSecondaryHoverBrush"),
            ("HavenAccentTertiaryHoverBrush", "CuiAccentTertiaryHoverBrush"), ("HavenAccentPressedBrush", "CuiAccentPressedBrush"),
            ("HavenAccentInkBrush", "CuiAccentInkBrush"),
            ("HavenAccentSoftBrush", "CuiAccentSoftBrush"), ("HavenBlueSoftBrush", "CuiAccentSoftBrush"),
            ("HavenInformationBrush", "CuiInformationBrush"), ("HavenLinkBrush", "CuiAccentBrush"),
            ("HavenNubBrush", "CuiAccentSecondaryBrush"), ("HavenAccentBorderBrush", "CuiFocusBrush"),
            ("HavenControlRadius", "CuiControlRadius"), ("HavenCardRadius", "CuiCardRadius"),
            ("HavenPopupRadius", "CuiPopupRadius"), ("HavenMotionDurationScale", "CuiMotionDurationScale")
        })
            resources[legacy] = resources[semantic];
        ApplyModelReasoningResources(resources);
    }

    /// <summary>
    /// Compatibility keys consumed by the retained shared model chip. Effort
    /// keeps its existing labels and thresholds; its fill and ink use the
    /// active theme's accent emphasis, including custom and high-contrast roles.
    /// </summary>
    internal static void ApplyModelReasoningResources(IResourceDictionary resources)
    {
        foreach (var (level, role) in new (string, string)[]
        {
            ("Low", "Tertiary"),
            ("Balanced", "Secondary"),
            ("High", "Primary"),
            ("Max", "PrimaryPressed")
        })
        {
            resources[$"HavenModelReasoning{level}Brush"] = resources[$"CuiAccent{role}Brush"];
            resources[$"HavenModelReasoning{level}ForegroundBrush"] = resources[$"CuiAccent{role}ForegroundBrush"];
        }
    }

    internal static void ApplyFontFamilies(IResourceDictionary resources, CuiAccessibilitySettings settings, CuiCustomFonts? custom)
    {
        var body = CuiTypography.ResolveFace(settings.InterfaceFontFamilyOverride,
            custom is null ? Fonts.CuiFontLibrary.BundledInterfaceFamily : CuiCustomThemeFonts.ResourceFamily(custom.Main.Family));
        var heading = CuiTypography.ResolveFace(settings.HeadingFontFamilyOverride,
            custom is null ? Fonts.CuiFontLibrary.BundledInterfaceFamily : CuiCustomThemeFonts.ResourceFamily(custom.Heading.Family));
        var code = CuiTypography.ResolveFace(settings.CodeFontFamilyOverride,
            custom is null ? Fonts.CuiFontLibrary.BundledCodeFamily : CuiCustomThemeFonts.ResourceFamily(custom.Code.Family));
        resources["CuiInterfaceFontFamily"] = body;
        resources["CuiHeadingFontFamily"] = heading;
        resources["CuiCodeFontFamily"] = code;
        resources["CuiRoleFontFamilies"] = new CuiRoleFontFamilies(body, heading, code,
            !string.IsNullOrWhiteSpace(settings.InterfaceFontFamilyOverride));
    }

    private static void ApplyAccessibilityResources(
        IResourceDictionary resources,
        CuiThemeExpression expression,
        CuiAccessibilitySettings settings,
        CuiLocalizationContext? localization)
    {
        resources["CuiFontFamilyInterface"] = CuiTypography.ResolveThemeInterfaceFontFamily(
            settings.HighContrast ? CuiTheme.Professional : expression.Theme, settings.InterfaceFontFamilyOverride);
        resources["CuiFontFamilyCode"] = CuiTypography.ResolveCodeFontFamily(settings.CodeFontFamilyOverride);
        resources["CuiFontWeightBody"] = CuiTypography.BodyWeight;
        resources["CuiFontSizeBody"] = CuiTypography.BodySize * expression.TypographyScale * settings.DisplayScale;
        resources["CuiFontSizeCaption"] = CuiTypography.CaptionSize * expression.TypographyScale * settings.DisplayScale;
        resources["CuiFontSizeHeading"] = CuiTypography.HeadingSize * expression.TypographyScale * settings.DisplayScale;
        resources["CuiFontSizeCode"] = CuiTypography.CodeSize * expression.TypographyScale * settings.DisplayScale;
        resources["CuiSpacingScale"] = expression.SpacingScale * settings.DisplayScale;
        resources["CuiControlHeightScale"] = expression.ControlHeightScale * settings.DisplayScale;
        resources["CuiElevationScale"] = expression.ElevationScale;
        resources["CuiDisplayScale"] = settings.DisplayScale;
        resources["CuiReduceMotion"] = settings.ReduceMotion;
        resources["CuiHighContrast"] = settings.HighContrast;
        resources["CuiFocusIndicatorThickness"] = settings.HighContrast ? 3d : 2d;
        resources["CuiStateCommunication"] = "IconAndLabel";

        foreach (var role in CuiAtlasDensityRoles.WeightedRoles)
        {
            var weight = expression.Theme != CuiTheme.Professional || settings.HighContrast
                ? (FontWeight)CuiAtlasDensityRoles.Weight(role)
                : role switch
                {
                    CuiFontRole.PageTitle or CuiFontRole.SectionTitle or CuiFontRole.DialogHeading => FontWeight.ExtraBold,
                    CuiFontRole.Navigation => FontWeight.SemiBold,
                    CuiFontRole.SelectedNavigation or CuiFontRole.SectionLabel => FontWeight.Bold,
                    _ => FontWeight.SemiBold
                };
            resources[CuiAtlasDensityRoles.ResourceKey(role)] = weight;
        }

        var culture = localization ?? new CuiLocalizationContext();
        resources["CuiCultureName"] = culture.Culture.Name;
        resources["CuiFlowDirection"] = culture.FlowDirection;
    }

    private static void ApplyAccentToResources(ResourceDictionary resources, CuiAccentPalette accents)
    {
        resources["CuiAccentBrush"] = CreateGradientBrush(accents.Primary);
        resources["CuiAccentPrimaryBrush"] = CreateGradientBrush(accents.Primary);
        resources["CuiAccentSecondaryBrush"] = CreateGradientBrush(accents.Secondary);
        resources["CuiAccentTertiaryBrush"] = CreateGradientBrush(accents.Tertiary);
        resources["CuiAccentPrimaryHoverBrush"] = CreateGradientBrush(Shift(accents.Primary, accents.Secondary.Start, 0.16));
        resources["CuiAccentSecondaryHoverBrush"] = CreateGradientBrush(Shift(accents.Secondary, Colors.White, 0.08));
        resources["CuiAccentTertiaryHoverBrush"] = CreateGradientBrush(Shift(accents.Tertiary, accents.Secondary.Start, 0.70));
        resources["CuiAccentPressedBrush"] = CreateGradientBrush(Shift(accents.Primary, accents.Tertiary.Middle, 0.22));
        resources["CuiAccentPrimaryColor"] = accents.Primary.Middle;
        resources["CuiAccentSecondaryColor"] = accents.Secondary.Middle;
        resources["CuiAccentTertiaryColor"] = accents.Tertiary.Middle;
        resources["CuiAccentInkBrush"] = new SolidColorBrush(accents.Foreground);
        resources["CuiAccentForegroundBrush"] = new SolidColorBrush(accents.Foreground);
        resources["CuiAccentSoftBrush"] = new SolidColorBrush(accents.SoftSurface);
    }

    private static LinearGradientBrush CreateGradientBrush(CuiAccentGradient gradient) =>
        new()
        {
            StartPoint = gradient.StartPoint,
            EndPoint = gradient.EndPoint,
            GradientStops =
            [
                new GradientStop(gradient.Start, 0d),
                new GradientStop(gradient.Middle, 0.52d),
                new GradientStop(gradient.End, 1d)
            ]
        };

    private static void SetBrush(string key, Color colour)
    {
        var resources = Application.Current?.Resources;
        if (resources is null) return;
        if (resources[key] is SolidColorBrush existing)
        {
            existing.Color = colour;
            return;
        }
        resources[key] = new SolidColorBrush(colour);
    }

    private static void SetGradient(string key, CuiAccentGradient gradient)
    {
        var resources = Application.Current?.Resources;
        if (resources is null) return;

        if (resources[key] is not LinearGradientBrush brush)
        {
            brush = CreateGradientBrush(gradient);
            resources[key] = brush;
        }
        else
        {
            while (brush.GradientStops.Count < 3)
                brush.GradientStops.Add(new GradientStop());
            while (brush.GradientStops.Count > 3)
                brush.GradientStops.RemoveAt(brush.GradientStops.Count - 1);

            brush.GradientStops[0].Color = gradient.Start;
            brush.GradientStops[0].Offset = 0d;
            brush.GradientStops[1].Color = gradient.Middle;
            brush.GradientStops[1].Offset = 0.52d;
            brush.GradientStops[2].Color = gradient.End;
            brush.GradientStops[2].Offset = 1d;
        }

        brush.StartPoint = gradient.StartPoint;
        brush.EndPoint = gradient.EndPoint;
    }

    private static void SetColour(string key, Color colour)
    {
        var resources = Application.Current?.Resources;
        if (resources is not null) resources[key] = colour;
    }

    private static void SetCornerRadius(string key, double radius)
    {
        var resources = Application.Current?.Resources;
        if (resources is null) return;
        resources[key] = new CornerRadius(Math.Max(0d, Math.Round(radius)));
    }

    private static CuiAccentGradient Shift(CuiAccentGradient source, Color toward, double amount) =>
        new(
            Blend(source.Start, toward, amount),
            Blend(source.Middle, toward, amount),
            Blend(source.End, toward, amount),
            source.StartPoint,
            source.EndPoint);

    private static Color Blend(Color first, Color second, double secondWeight)
    {
        var weight = Math.Clamp(secondWeight, 0d, 1d);
        return Color.FromArgb(
            (byte)Math.Round(first.A + ((second.A - first.A) * weight)),
            (byte)Math.Round(first.R + ((second.R - first.R) * weight)),
            (byte)Math.Round(first.G + ((second.G - first.G) * weight)),
            (byte)Math.Round(first.B + ((second.B - first.B) * weight)));
    }

    private static Color WithAlpha(Color value, byte alpha) =>
        Color.FromArgb(alpha, value.R, value.G, value.B);

    // Surface thresholds use a 0–1 scale. Avalonia supplies 8-bit channels.
    private static double Luminance(Color colour) =>
        ((0.2126d * colour.R) + (0.7152d * colour.G) + (0.0722d * colour.B)) / 255d;
}
