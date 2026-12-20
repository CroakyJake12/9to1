using Avalonia.Controls;

namespace HavenOS.Apps.Browse;

/// <summary>
/// Typed host bridge for the Haven/browser contextual-agent entry. The
/// production host owns the single shared CUI composer and the canonical
/// IHavenBrowserContextService binding; Browse owns only the entry command,
/// panel placement and live bindings that project this host's state.
/// </summary>
public interface IBrowseContextualAgentHost : IAsyncDisposable
{
    Control View { get; }
    bool IsOpen { get; }
    string Status { get; }
    event Action? Changed;
    Task ToggleAsync(CancellationToken token = default);
    Task CloseAsync(CancellationToken token = default);
}
