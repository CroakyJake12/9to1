#if !ANDROID
using System.IO;
using System.Security.Cryptography;
using System.Text;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Application.Play;
using Haven.Browser;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Play;
using Haven.Desktop.Views.Shell;
using HavenOS.AIStudio;
using HavenOS.Home.Core;
using HavenOS.Apps.Browse;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop;

public sealed partial class App
{
    internal sealed partial class UnifiedWorkspaceHost
    {
        private IEnumerable<NativeAppContentRegistration> ExperimentRegistrations(CuiThemePreferenceContext theme)
        {
            bool Current(BrowseAppContentRequest request) => IsCurrent && OriginalClose is null &&
                request.Privacy == BrowserTabPrivacy.Standard && _actor?.ProfileId == request.ProfileId &&
                _chrome?.State.SelectedTabId == request.TabId &&
                _chrome.ObserveOriginalAppContent(request.TabId) is { IsPublicationCurrent: true } origin &&
                origin.Address == request.Address;

            async Task Open(BrowseAppContentRequest request, AppContentAddress destination, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                if (!Current(request) || _workspace is not { } workspace ||
                    !workspace.TryQueueNavigationOriginal(new(request.TabId, destination, true), Task.CompletedTask, out var movement) ||
                    movement is null) throw new InvalidOperationException("Keep this tab open while navigating.");
                await movement;
                if (_chrome?.State.SelectedTab.Address != destination)
                    throw new InvalidOperationException("Could not open the requested destination.");
            }

            SelectedLocalText? LocalText(AuthenticatedResourceActor actor, BrowseAppContentRequest request) =>
                _services.GetService<HomeModelSelectionSource>() is { } selection
                    ? new SelectedLocalText(_services.GetRequiredService<IProviderModelClient>(), selection,
                        _services.GetRequiredService<UserPreferencesService>(), actor, () => actor == _actor && Current(request))
                    : null;

            yield return ModelWorkspaceAppContentFactory.Local(_services, _home, _appLifetime, _windowLifetime,
                "play", "Play", HavenAppRouteKind.Play, (actor, run, request) =>
                {
                    var local = LocalText(actor, request) is { } text ? new LocalPlayTurns(text) : null;
                    var turns = _services.GetService<IPlayDulcheTurns>() ?? local;
                    return new PlayPage(_services.GetRequiredService<PlaySessionService>(),
                        _services.GetRequiredService<GenerativeUiEventRouter>(), turns)
                    {
                        InterfaceTheme = theme, RunInTab = run, AdmitLibrary = EnsureLayoutStoreAsync,
                        GenerateQuiz = local is null ? null : local.GenerateQuizAsync,
                        OpenDraft = async token =>
                        {
                            const string prompt = "Help me design a new Play game. Ask me who is playing and what kind of game I want.";
                            var address = await CreateChatDraftAsync(request, prompt, () => Current(request), token);
                            await Open(request, address, token);
                        }
                    };
                });
            yield return ModelWorkspaceAppContentFactory.Local(_services, _home, _appLifetime, _windowLifetime,
                "studio", "AI Studio", HavenAppRouteKind.ModeWorkspace, (actor, run, request) =>
                {
                    var profile = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(actor.ProfileId)));
                    var directory = Path.Combine(_services.GetRequiredService<IAppPaths>().DataDirectory, "AIStudio", profile);
                    var runtime = _services.GetService<IStudioRuntimeAdapter>();
                    if (runtime is null && LocalText(actor, request) is { } local)
                        runtime = new StudioLocalTextRuntime(local);
                    var api = new AIStudioApi(new JsonStudioProjectStore(directory),
                        runtime ?? new UnavailableStudioRuntimeAdapter(),
                        _services.GetService<ICanonicalAgentBuilderAdapter>() ?? new UnavailableCanonicalAgentBuilderAdapter(),
                        new JsonStudioResourceStore(directory),
                        _services.GetService<IStudioPermissionSimulationAdapter>() ?? new UnavailableStudioPermissionSimulationAdapter(),
                        _services.GetService<IStudioContextInspectorAdapter>() ?? new UnavailableStudioContextInspectorAdapter(),
                        _services.GetService<IStudioReplayAdapter>() ?? new UnavailableStudioReplayAdapter());
                    var assistants = SpacesBrowseAppContentSession.CreateAssistantRouteAddress(null);
                    var specialists = AppContentAddress.Parse($"9to1://spaces/selected/{SpaceRegistry.ChatSpaceId:D}/specialists");
                    return new StudioSurface(api, new StudioAgentDestinations(
                        token => Open(request, assistants, token), token => Open(request, specialists, token)),
                        _services.GetService<StudioSpeech>())
                    {
                        InterfaceTheme = theme,
                        InTab = action => run(action)
                    };
                });
        }
    }
}
#endif
