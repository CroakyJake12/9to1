namespace CakeOS.Cui.Themes;

/// <summary>
/// The Atlas v5.2 owner density roles. The editable Atlas installs one
/// selector-scoped weight patch after every earlier construction normaliser:
/// page and section titles are 900, section labels 750, commands and navigation
/// 700, selected navigation 800, field labels 700 and dialog headings 850.
/// These are semantic surface roles, so the shared shell publishes them once and
/// every screen consumes them through <see cref="CuiFontRole"/> instead of
/// restating a literal weight.
/// </summary>
public static class CuiAtlasDensityRoles
{
    public const int PageTitleWeight = 900;
    public const int SectionTitleWeight = 900;
    public const int SectionLabelWeight = 750;
    public const int CommandWeight = 700;
    public const int NavigationWeight = 700;
    public const int SelectedNavigationWeight = 800;
    public const int FieldLabelWeight = 700;
    public const int DialogHeadingWeight = 850;

    /// <summary>The roles whose weight the owner density patch defines. The
    /// remaining roles keep the body, heading, code and custom-theme typography
    /// they already had.</summary>
    public static IReadOnlyList<CuiFontRole> WeightedRoles { get; } =
    [
        CuiFontRole.PageTitle,
        CuiFontRole.SectionTitle,
        CuiFontRole.SectionLabel,
        CuiFontRole.Navigation,
        CuiFontRole.SelectedNavigation,
        CuiFontRole.FieldLabel,
        CuiFontRole.DialogHeading
    ];

    public static int Weight(CuiFontRole role) => role switch
    {
        CuiFontRole.PageTitle => PageTitleWeight,
        CuiFontRole.SectionTitle => SectionTitleWeight,
        CuiFontRole.SectionLabel => SectionLabelWeight,
        CuiFontRole.Navigation => NavigationWeight,
        CuiFontRole.SelectedNavigation => SelectedNavigationWeight,
        CuiFontRole.FieldLabel => FieldLabelWeight,
        CuiFontRole.DialogHeading => DialogHeadingWeight,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role,
            "This role has no owner density weight.")
    };

    /// <summary>The resource key the theme publishes and the projection reads.</summary>
    public static string ResourceKey(CuiFontRole role) => role switch
    {
        CuiFontRole.PageTitle => "CuiPageTitleFontWeight",
        CuiFontRole.SectionTitle => "CuiSectionTitleFontWeight",
        CuiFontRole.SectionLabel => "CuiSectionLabelFontWeight",
        CuiFontRole.Navigation => "CuiNavigationFontWeight",
        CuiFontRole.SelectedNavigation => "CuiSelectedNavigationFontWeight",
        CuiFontRole.FieldLabel => "CuiFieldLabelFontWeight",
        CuiFontRole.DialogHeading => "CuiDialogTitleFontWeight",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role,
            "This role has no owner density resource.")
    };
}
