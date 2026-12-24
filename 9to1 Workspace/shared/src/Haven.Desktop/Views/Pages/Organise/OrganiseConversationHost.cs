using Avalonia.Controls;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Organise;

/// <summary>BrowserPage wrapper reusing the canonical CUI <see cref="OrganiseConversationCuiView"/>
/// instead of a parallel hardcoded Avalonia form.</summary>
internal sealed class OrganiseConversationHost : UserControl, IDisposable
{
    private readonly OrganiseConversationCuiView _view;

    public OrganiseConversationHost(V10OrganiseContextService? service)
    {
        _view = new OrganiseConversationCuiView(service);
        Content = _view;
    }

    public void SetActiveApp(string app) => _view.SetActiveApp(app);
    public void Dispose() => _view.Dispose();
}
