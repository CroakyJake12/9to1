using CakeOS.Cui.Runtime;
using Haven.Application;

namespace Haven.Desktop.Services;

internal enum ConversationWidth { Compact, Natural, Wide }

internal sealed record ConversationLayout(ConversationWidth Width)
{
    public static ConversationLayout Default { get; } = new(ConversationWidth.Natural);
    // Reuse the existing profile record and chat measures. Multi-pane
    // editors use a larger bound so their navigation and tools still fit.
    internal CuiContentWidth ContentWidth => new(ColumnWidth / Default.ColumnWidth, Width switch
    {
        ConversationWidth.Compact => 1080,
        ConversationWidth.Wide => double.PositiveInfinity,
        _ => 1680
    });

    public double ColumnWidth => Width switch
    {
        ConversationWidth.Compact => 580,
        ConversationWidth.Wide => 1040,
        _ => 736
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
