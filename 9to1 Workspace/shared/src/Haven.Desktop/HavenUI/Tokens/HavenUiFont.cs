using Avalonia.Controls;
using Avalonia.Media;

namespace Haven.Desktop.HavenUI.Tokens;

/// <summary>
/// Resolves scoped CUI chrome typography, with the legacy global choice as fallback.
/// Authored document paragraphs use HavenDocumentFont instead.
/// Montserrat remains the bundled default and final fallback; a user-selected
/// installed family is expressed as an Avalonia fallback chain so a missing
/// font degrades safely instead of breaking layout.
/// </summary>
internal static class HavenUiFont
{
    internal const string DefaultFamily = "Montserrat";
    private const string BundledMontserrat = "avares://Haven/Assets/Fonts/MontserratStatic#Montserrat";

    private static string? _userFamily;

    /// <summary>The selected family name, or null when using bundled Montserrat.</summary>
    internal static string? UserFamily => _userFamily;

    /// <summary>
    /// Sets the global selection; null or empty restores Montserrat. Names are
    /// validated against installed system fonts at selection time.
    /// </summary>
    internal static void SetUserFamily(string? family) =>
        _userFamily = string.IsNullOrWhiteSpace(family) || family.Trim().Equals(DefaultFamily, StringComparison.OrdinalIgnoreCase)
            ? null
            : family.Trim();

    /// <summary>
    /// Maps a HUI/AXAML requested family to the concrete Avalonia family.
    /// Default chrome follows its CUI scope; an authored Montserrat declaration
    /// retains the bundled face instead of being mistaken for that default.
    /// </summary>
    internal static FontFamily Resolve(string requested, Control? scope = null, bool useInterfaceFont = true)
    {
        if (!requested.Equals(DefaultFamily, StringComparison.OrdinalIgnoreCase))
            return new FontFamily(requested);
        if (!useInterfaceFont) return new FontFamily(BundledMontserrat);
        // Retained Haven scenes are specialised content inside the owning CUI
        // scope. Their canonical chrome font follows that scope just like their
        // semantic brushes; never publish a local theme into the global choice.
        // Explicit authored families and HavenDocumentFont remain independent.
        if (scope is not null)
        {
            if (scope.TryFindResource("CuiInterfaceFontFamily", out var family) && family is FontFamily resolved)
                return resolved;
            if (scope.TryFindResource("CuiFontFamilyInterface", out var value) && value is string name
                && !string.IsNullOrWhiteSpace(name))
                return new FontFamily(name);
        }
        return _userFamily is null
            ? new FontFamily(BundledMontserrat)
            : new FontFamily($"{_userFamily}, {BundledMontserrat}");
    }

    /// <summary>Reports whether a family is available through the OS/application font collection.</summary>
    internal static bool IsInstalled(string name)
    {
        try
        {
            return FontManager.Current.SystemFonts.Any(font => font.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }
}
