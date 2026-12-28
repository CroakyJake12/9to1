using Haven.Application;
using Haven.Desktop.Views.Shell.NativePresentation;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Views.Shell;

public sealed partial class MainView
{
    private NativeChatSidebar? _nativeChatSidebar;
    private StudyAssignmentsSidebarCoordinator? _studyAssignmentsSidebar;

    private void InitialiseNativeChatSidebar()
    {
        var services = App.Services ?? throw new InvalidOperationException("9to1 services are unavailable while constructing the Chat sidebar.");
        _nativeChatSidebar = new NativeChatSidebar(
            _conversations,
            _containers,
            OpenNativeConversationAsync,
            StartNativeConversationAsync,
            OpenNativeContainerAsync,
            production: services.GetRequiredService<IConversationProductionRepository>(),
            spaces: services.GetService<SpaceRegistry>(),
            // MainView is constructed before lifecycle.StartupAsync migrates SQLite on Android and desktop.
            // MainView.InitializeAsync triggers the initial sidebar load once the database is ready.
            loadOnConstruct: false);
        _nativeChatSidebar.ManageSpacesRequested += (_, _) => _ = OpenSpacesAsync();
        _nativeChatSidebar.TeamChatRequested += (_, _) => _ = OpenChatSpacePageAsync();

        _studyAssignmentsSidebar = new StudyAssignmentsSidebarCoordinator(
            _nativeChatSidebar,
            _containers,
            services.GetRequiredService<IStudyPlannerService>(),
            OpenPlan);
        NativeSidebarHost.Content = _nativeChatSidebar;
    }
}
