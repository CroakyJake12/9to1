using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Services;

// A separate guarded record avoids changing the format of existing width
// preferences. Missing data always means diagnostics are hidden.
internal sealed record ChatDiagnostics([property: System.Text.Json.Serialization.JsonRequired] bool Enabled);

internal enum ConversationWidth { Compact, Natural, Wide }

internal sealed record ConversationLayout(ConversationWidth Width)
{
    public static ConversationLayout Default { get; } = new(ConversationWidth.Natural);
    // CUI columns were authored at the original Natural width. Keep that
    // exact measure as Compact even when the default selection is wider.
    private const double AuthoredWidth = 736;
    internal CuiContentWidth ContentWidth => new(ColumnWidth / AuthoredWidth, Width switch
    {
        ConversationWidth.Compact => 1680,
        ConversationWidth.Wide => double.PositiveInfinity,
        _ => 2048
    });

    public double ColumnWidth => Width switch
    {
        ConversationWidth.Compact => AuthoredWidth,
        ConversationWidth.Wide => 1040,
        _ => 896
    };
}

/// <summary>Shares the active profile's guarded layout owner across the
/// settings view, hosted apps, chats and assistant conversations.</summary>
internal sealed class ConversationLayoutService
{
    private AuthenticatedResourceActor? _actor;
    private HavenLayoutPreferences<ConversationLayout>? _store;
    private HavenLayoutPreferences<ChatDiagnostics>? _diagnostics;

    private Func<ModeDefinition, bool>? _suggestApp;

    public void Attach(AuthenticatedResourceActor actor, HavenLayoutPreferences<ConversationLayout> store,
        HavenLayoutPreferences<ChatDiagnostics> diagnostics) => Attach(actor, store, diagnostics, null);

    internal void Attach(AuthenticatedResourceActor actor, HavenLayoutPreferences<ConversationLayout> store,
        HavenLayoutPreferences<ChatDiagnostics> diagnostics, Func<ModeDefinition, bool>? suggestApp)
    {
        _actor = actor;
        _suggestApp = suggestApp;
        _store = store;
        _diagnostics = diagnostics;
    }

    internal bool CanSuggest(AuthenticatedResourceActor actor, ModeDefinition app) =>
        _actor == actor && (_suggestApp?.Invoke(app) ?? true);

    public HavenLayoutPreferences<ChatDiagnostics>? DiagnosticsFor(AuthenticatedResourceActor actor) =>
        _actor == actor ? _diagnostics : null;

    public HavenLayoutPreferences<ConversationLayout>? For(AuthenticatedResourceActor actor) =>
        _actor == actor ? _store : null;
}
