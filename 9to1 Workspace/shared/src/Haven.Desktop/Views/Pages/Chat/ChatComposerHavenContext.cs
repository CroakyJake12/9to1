namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>Product presentation of one explicit rounded Haven/browser context
/// pill. Identity, kind, title, icon-before-title, distinct Remove/Details and
/// stale-target state are projected from the canonical browser context view.</summary>
public sealed record ChatComposerHavenPill(
    string PillId,
    string Kind,
    string ItemId,
    string Title,
    string IconSource,
    bool IconBeforeTitle,
    bool Rounded,
    string ItemIdentity,
    bool Stale,
    bool NeedsFreshTarget,
    string? StaleExplanation)
{
    public string StateLabel => Stale ? "Stale" : string.Empty;
    public bool ShowStateLabel => Stale;
    public string AccessibleName => $"{Kind} context: {Title} ({ItemIdentity})" +
        (Stale ? "; stale, choose a fresh target, instruction preserved" : string.Empty);
    public string DetailsAccessibleName => $"Open details for {Title}";
    public string RemoveAccessibleName => $"Remove {Title} from context";
    public string CapturedRevisionLabel => string.Empty;
}

/// <summary>One separately selectable browser operation choice in the shared
/// composer. Reading the page, controlling the current tab and operating
/// selected tabs are never merged or defaulted by product code.</summary>
public sealed record ChatComposerHavenOperationChoice(
    string ChoiceId,
    string Label,
    bool Selected,
    string Description)
{
    public string Indicator => Selected ? "✓" : "○";
    public string AccessibleName => (Selected ? "Selected: " : "Not selected: ") + Label;
    public string StateLabel => Selected ? "On" : "Off";
}

/// <summary>Captured source/scope and permitted operations for the opened
/// context pill. Denied scope carries no captured source payload.</summary>
public sealed record ChatComposerHavenDetails(
    string PillId,
    string Kind,
    string ItemId,
    string Title,
    string? CapturedSource,
    string CapturedRevision,
    string AvailableScope,
    string ScopeState,
    bool GrantsSourceAccess,
    bool Stale,
    bool NeedsFreshTarget,
    string? StaleExplanation,
    IReadOnlyList<string> PermittedOperations)
{
    public string Heading => Title;
    public string KindLabel => Kind switch
    {
        "tab" => "Tab",
        "group" => "Group",
        "workspace" => "Workspace",
        "artifact" => "Artifact",
        _ => Kind
    };
    public string IdentityLine => Kind + ":" + ItemId;
    public string RevisionLine => "Captured revision: " + CapturedRevision;
    public string CapturedSourceText => CapturedSource ?? string.Empty;
    public string CapturedSourceNote => CapturedSource is null
        ? "Source access is denied for this account; captured content is not shown."
        : "Captured source is available to this account only in this composer.";
    public bool ShowCapturedSource => !string.IsNullOrEmpty(CapturedSource);
    public string ScopeLine => $"Available scope: {AvailableScope} · {ScopeState}";
    public string AccessLine => ScopeState == "denied"
        ? "Access denied neutrally — the context target remains listed without its source."
        : "Access is limited to the captured item scope above.";
    public string PermittedOperationsLine => PermittedOperations.Count == 0
        ? "No browser operation is selected; the target is context only."
        : "Permitted operations: " + string.Join(", ", PermittedOperations);
    public bool ShowStaleExplanation => !string.IsNullOrEmpty(StaleExplanation);
    public string StaleExplanationText => StaleExplanation ?? string.Empty;
    public string StateLabel => Stale ? "Stale · choose a fresh target; instruction preserved" : "Current";
}

/// <summary>One actual browser candidate returned by canonical contextual
/// option filtering for choosing a fresh target.</summary>
public sealed record ChatComposerHavenFreshChoice(
    string ChoiceId,
    string Kind,
    string ItemId,
    string Title,
    string IconSource)
{
    public string Subtitle => Kind + " · " + ItemId;
    public string AccessibleName => $"Use fresh {Kind} target {Title}";
}

/// <summary>One explicit browser target offered by the shared-composer
/// plus/Attach control. Choosing it appends the target through canonical
/// AddTargetAsync and keeps the typed draft as the preserved instruction.</summary>
public sealed record ChatComposerHavenAttachChoice(
    string ChoiceId,
    string Kind,
    string ItemId,
    string Title,
    string IconSource)
{
    public string Subtitle => Kind + " · " + ItemId;
    public string AccessibleName => $"Attach {Kind} target {Title}";
}

/// <summary>
/// Optional canonical Haven/browser contextual-agent context owned by a
/// composer source. The shared canonical composer renders its explicit pills,
/// details, separate browser operation choices and stale-target recovery
/// through this typed port; the source delegates every mutation to the
/// canonical service and owns no context state of its own.
/// </summary>
public interface IChatComposerHavenContext
{
    bool HasContext { get; }
    IReadOnlyList<ChatComposerHavenPill> Pills { get; }
    string? StaleMessage { get; }
    bool FreshTargetRequested { get; }
    IReadOnlyList<ChatComposerHavenOperationChoice> OperationChoices { get; }
    ChatComposerHavenDetails? Details { get; }
    string FreshQuery { get; }
    IReadOnlyList<ChatComposerHavenFreshChoice> FreshChoices { get; }
    string? FreshMessage { get; }
    bool AttachOpen { get; }
    string AttachQuery { get; }
    IReadOnlyList<ChatComposerHavenAttachChoice> AttachChoices { get; }
    string? AttachMessage { get; }
    ValueTask OpenDetails(string pillId);
    ValueTask CloseDetails();
    ValueTask RemoveTarget(string pillId);
    ValueTask ToggleOperation(string choiceId);
    ValueTask SetFreshQuery(string query);
    ValueTask PickFreshTarget(string choiceId);
    ValueTask SetAttachQuery(string query);
    ValueTask AddTarget(string choiceId);
}

/// <summary>Item-type icons rendered before the pill title in the shared
/// canonical composer, packaged as strict currentColor CUI SVG assets.</summary>
public static class ChatComposerHavenIcons
{
    public static string For(string kind) => kind switch
    {
        "tab" => "avares://Haven/Assets/context-tab.svg",
        "group" => "avares://Haven/Assets/context-group.svg",
        "workspace" => "avares://Haven/Assets/context-workspace.svg",
        "artifact" => "avares://Haven/Assets/context-artifact.svg",
        _ => "avares://Haven/Assets/context.svg"
    };
}
