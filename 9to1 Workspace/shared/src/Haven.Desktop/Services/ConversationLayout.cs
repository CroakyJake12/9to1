using CakeOS.Cui.Runtime;
using Haven.Application;

namespace Haven.Desktop.Services;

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

    public void Attach(AuthenticatedResourceActor actor, HavenLayoutPreferences<ConversationLayout> store)
    {
        _actor = actor;
        _store = store;
    }

    public HavenLayoutPreferences<ConversationLayout>? For(AuthenticatedResourceActor actor) =>
        _actor == actor ? _store : null;
}
