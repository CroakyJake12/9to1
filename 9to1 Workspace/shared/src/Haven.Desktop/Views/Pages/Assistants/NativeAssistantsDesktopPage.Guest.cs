#if !ANDROID
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Desktop.Views.Pages.MiniComputer;
using HavenOS.Apps.Assistants.Contracts;
using HavenOS.Apps.Assistants.MiniComputer;
using HavenOS.Apps.Assistants.NativeUI;
using HavenOS.Apps.MiniComputer;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Views.Pages.Assistants;

internal sealed partial class NativeAssistantsDesktopPage
{
    private void BindGuestConsole(AssistantsNativeCuiSurface surface)
    {
        if (!OperatingSystem.IsLinux() || _miniComputerManagement is null ||
            _provider.GetService<QemuKvmProvider>() is not { } qemu ||
            _provider.GetService<IQemuSupervisor>() is not { } supervisor ||
            _provider.GetService<IVirtualComputerPresentation>() is not { } host ||
            !ReferenceEquals(host.Controller, _miniComputerManagement) || !host.Revoked.CanBeCanceled) return;

        bool Supported(AssistantMiniComputerChoice choice) =>
            choice.ProviderId == QemuKvmProvider.Identity.Value && !host.Revoked.IsCancellationRequested &&
            qemu.OriginalClose is null && supervisor.HasAdmittedRuntime &&
            surface.CurrentConversationBinding is { } actual && ReferenceEquals(actual, host.CurrentBinding) &&
            ReferenceEquals(_miniComputerManagement, host.Controller) &&
            host.Supports(choice, GuestConsoleAction.View);

        Task Present(AssistantConversationBinding binding, AssistantMiniComputerChoice guest, CancellationToken caller) =>
            _work.RunAsync(async original =>
            {
                using var lifetime = original.CreateOwnedLinkedScope(caller, _window.Token, host.Revoked);
                var token = lifetime.Token;
                var generation = surface.PresentationGeneration;
                await RequireReadyAsync(original, token);
                DemandPublication(surface);
                if (!surface.IsPresentationCurrent(binding, generation) || !Supported(guest)) return;
                var theme = this.GetVisualAncestors().OfType<App.UnifiedWorkspaceHost>().FirstOrDefault()?.RecoveryTheme;
                await using var page = Acquire(original, () => new VirtualComputerPage(host, theme, guest));
                var dialog = Acquire(original, () => new Window
                {
                    Title = "Virtual Computer", Width = 1000, Height = 700, MinWidth = 600, MinHeight = 420,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = page
                });
                try
                {
                    using var close = token.Register(() =>
                        Dispatcher.UIThread.Post(() => { if (dialog.IsVisible) dialog.Close(); }));
                    token.ThrowIfCancellationRequested();
                    if (!surface.IsPresentationCurrent(binding, generation) || !Supported(guest)) return;
                    await original.AwaitAsync(Acquire(original, () => dialog.ShowDialog(_originalWindow)));
                }
                finally
                {
                    dialog.Content = null;
                    if (dialog.IsVisible) dialog.Close();
                }
            });
        surface.BindVirtualComputerConsole(Supported, Present);
    }
}
#endif
