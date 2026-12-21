using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.ViewModels;
using Haven.Desktop.Views.Pages.Organise;

namespace Haven.Desktop.Views.Pages.Browser;

public sealed partial class BrowserPage
{
    private V10OrganiseContextService? _organiseContext;
    private OrganiseConversationHost? _organiseConversationView;
    private bool _isOrganiseConversationOpen;

    public bool IsOrganiseConversationOpen
    {
        get => _isOrganiseConversationOpen;
        private set => SetProperty(ref _isOrganiseConversationOpen, value);
    }

    public RelayCommand ToggleOrganiseConversationCommand { get; private set; } = null!;

    private void InitializeOrganiseConversation(V10OrganiseContextService? organiseContext)
    {
        _organiseContext = organiseContext;
        _organiseConversationView = new OrganiseConversationHost(organiseContext);
        _nativeControls.Register(_havenScene.OrganiseConversationHost, _organiseConversationView);
        ToggleOrganiseConversationCommand = new RelayCommand(ToggleOrganiseConversation);
    }

    private void ToggleOrganiseConversation()
    {
        IsOrganiseConversationOpen = !IsOrganiseConversationOpen;
        _havenScene.RefreshOrganiseVisibility();
    }
}
