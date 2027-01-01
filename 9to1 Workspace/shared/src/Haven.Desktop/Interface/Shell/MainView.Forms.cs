using Haven.Core;
using Haven.Desktop.Services;
#if !ANDROID
using CakeOS.Cui.Themes;
using Haven.Desktop.Views.Pages.Forms;
using HavenOS.Home.Core;
using Microsoft.Extensions.DependencyInjection;
#endif

namespace Haven.Desktop.Views.Shell;

public sealed partial class MainView
{
    private const string FormsTabKey = "haven-forms";

    public void OpenForms()
    {
        var existing = OpenTabs.FirstOrDefault(item => item.Key.Equals(FormsTabKey, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            SelectedTab = existing;
            return;
        }

#if !ANDROID
        if (App.Services is { } services && services.GetService<HomeNativeWindowsComposition>() is { } home)
        {
            _ = OpenFormsInOriginalShellAsync(services, home);
            return;
        }
#endif
        ShowFormsUnavailable();
    }

    private void ShowFormsUnavailable() => _notifications.Show("Forms unavailable",
        "Open Forms from Home with a local profile to review library access.", ToastKind.Warning, TimeSpan.FromSeconds(5));

#if !ANDROID
    // Document shells borrow the same actor-bound workspace as the unified host.
    // Never construct a response editor from a submissions store alone.
    private Task? _openingForms;

    private async Task OpenFormsInOriginalShellAsync(IServiceProvider services, HomeNativeWindowsComposition home)
    {
        if (_openingForms is { IsCompleted: false }) return;
        try
        {
            await (_openingForms = _originalShellWork.RunAsync(async original =>
            {
                original.BindPublicationGuard(() => !IsDisposed && ReferenceEquals(App.Services, services));
                var actor = await original.AwaitAsync(home.Profiles.GetCurrentAsync(original.Token).AsTask())
                    ?? throw new UnauthorizedAccessException();
                original.DemandPublication();
                DemandCanonicalPageAcquisition();
                var page = new LocalWorkspaceContent(home.Profiles, actor, run =>
                    new FormsWorkspace(new LocalFormLibrary(services, home, actor), run,
                        services.GetService<CuiThemePreferenceContext>()));
                RetainOriginalCanonicalPage(page);
                try
                {
                    await original.AwaitAsync(page.InitializeAsync(original.Token));
                    await PublishOriginalCanonicalTabAsync(original, () => page.PublishOriginalTab(() =>
                    {
                        if (OpenTabs.Any(tab => tab.Key.Equals(FormsTabKey, StringComparison.OrdinalIgnoreCase)))
                            throw new InvalidOperationException("Forms is already open.");
                        AddOrSelectTab(FormsTabKey, "Forms", page, closeable: true, surface: HavenSurface.Forms, forceNewTab: true);
                    }));
                }
                catch
                {
                    await original.AwaitAsync(page.CloseAndDrainAsync());
                    throw;
                }
            }));
        }
        catch (OperationCanceledException) when (IsDisposed) { }
        catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException or IOException)
        {
            if (!IsDisposed) ShowFormsUnavailable();
        }
    }
#endif
}
