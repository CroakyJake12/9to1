#if !ANDROID
using System.IO;
using System.Runtime.InteropServices;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Terminal;
using Haven.Desktop.Views.Shell;
using Haven.Infrastructure.Terminal;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop;

public sealed partial class App
{
    internal sealed partial class UnifiedWorkspaceHost
    {
        private IEnumerable<NativeAppContentRegistration> TerminalRegistration(CuiThemePreferenceContext theme)
        {
            if (!OperatingSystem.IsLinux() || RuntimeSafetyState.IsSafeMode || !new DesktopLinuxPtyFactory().IsSupported) yield break;
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!Path.IsPathFullyQualified(home) || !Directory.Exists(home)) yield break;
            var environment = new TerminalEnvironmentDescriptor(new TerminalEnvironmentId("desktop-local"),
                "9to1.desktop", TerminalEnvironmentKind.LocalHost, "This computer", TerminalEnvironmentConnectionState.Ready,
                "Linux", RuntimeInformation.ProcessArchitecture.ToString(),
                TerminalEnvironmentCapability.InteractivePty | TerminalEnvironmentCapability.Resize |
                TerminalEnvironmentCapability.Signals);
            // Ignore relative PATH entries and project-local shell lookalikes.
            static bool LocalExecutable(TerminalShellProfile profile)
            {
                if (!OperatingSystem.IsLinux() || profile.State != TerminalEnvironmentConnectionState.Ready ||
                    Path.GetDirectoryName(profile.Executable) is not ("/usr/bin" or "/bin")) return false;
                try
                {
                    var mode = File.GetUnixFileMode(profile.Executable);
                    return (mode & (UnixFileMode.OtherWrite | UnixFileMode.GroupWrite | UnixFileMode.SetUser |
                        UnixFileMode.SetGroup)) == 0 && (mode & UnixFileMode.OtherExecute) != 0;
                }
                catch (Exception error) when (error is UnauthorizedAccessException or IOException) { return false; }
            }
            var profiles = TerminalShellProfileDiscovery.Discover(environment)
                .Where(LocalExecutable)
                .ToArray();
            if (profiles.Length == 0) yield break;
            yield return ModelWorkspaceAppContentFactory.Local(_services, _home, _appLifetime, _windowLifetime,
                "terminal", "Terminal", HavenAppRouteKind.Terminal, (actor, run) =>
                {
                    var preferences = _services.GetRequiredService<UserPreferencesService>();
                    var mode = preferences.CommandPermission;
                    bool Current() => IsCurrent && actor == _actor && !RuntimeSafetyState.IsSafeMode &&
                        mode == preferences.CommandPermission &&
                        _home.OriginalCloseTask is null && _home.OriginalProcessRetirementRequestTask is null;
                    // The session starts only from an explicit foreground shell choice.
                    // It is never registered as a provider for a model or command request.
                    async Task<bool> Admit(TerminalSessionStartRequest request, CancellationToken token)
                    {
                        if (!Current() || !_actualWindow.IsActive || request.WorkingDirectory != home ||
                            !profiles.Any(profile => profile.Id == request.ShellProfileId && LocalExecutable(profile))) return false;
                        var current = await _home.Profiles.GetCurrentAsync(token);
                        token.ThrowIfCancellationRequested();
                        return current == actor && Current() && _actualWindow.IsActive;
                    }
                    var clipboard = _actualWindow.Clipboard is null ? null :
                        new AvaloniaTopLevelClipboardService(_actualWindow, null);
                    var access = new LocalTerminalAccess(environment, profiles, "bash", "monospace",
                        _windowLifetime, Current, Admit, clipboard);
                    return new TerminalWorkspacePage(access, preferences,
                        _services.GetRequiredService<TerminalCommandActivityHub>(), home, theme, run);
                });
        }
    }
}
#endif
