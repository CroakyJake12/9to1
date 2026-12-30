#if !ANDROID
using Avalonia.Threading;
using Haven.Application;
using Haven.Application.Haven;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using HavenOS.Apps.Browse;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop;

public sealed partial class App
{
    internal sealed partial class UnifiedWorkspaceHost
    {
        private readonly object _homeSelectionOwner = new();

        private void ApplyProfileSelection(HavenModelProjectionSnapshot? snapshot, AuthenticatedResourceActor actor)
        {
            Dispatcher.UIThread.VerifyAccess();
            if (!IsCurrent || _actor != actor || _chrome is not { } chrome) return;
            var name = NewChatPage.HomeRequestName(snapshot);
            if (snapshot is not null && (name is null || snapshot.Actor != actor ||
                snapshot.AuthenticationRevision != actor.AuthenticationRevision || snapshot.RouteRevision <= 0 ||
                string.IsNullOrWhiteSpace(snapshot.RouteId))) return;

            var identity = snapshot is { LocalityKnown: true, ProviderId: { } provider, ModelId: { } model }
                ? new ModelProviderIdentity(provider, model, snapshot.IsLocal) : null;
            _services.GetService<UserPreferencesService>()?.ProjectHomeSelection(_homeSelectionOwner, name, actor, identity);
            _workWidget?.ApplyRoute(snapshot, actor);
            foreach (var tab in chrome.State.Tabs.ToArray())
            {
                if (!IsCurrent || _actor != actor || !ReferenceEquals(_chrome, chrome)) return;
                if (tab.ProfileId != actor.ProfileId || tab.Privacy != BrowserTabPrivacy.Standard) continue;
                NativeAppContentRegistry.ApplyProfileSelection(chrome.ObserveOriginalAppContent(tab.Id), tab.Id, actor, snapshot);
            }
        }

        private async Task ControlModelWorkAsync(HomeModelActivity activity, HomeModelActivity.Row row,
            ModelWorkCommand command, AuthenticatedResourceActor actor, CancellationToken token)
        {
            Dispatcher.UIThread.VerifyAccess();
            if (!activity.Issued(row) || _actor != actor || _chrome is not { } chrome) return;
            var source = row.Source;
            activity.Report("");
            try
            {
                if (command == ModelWorkCommand.Open && chrome.State.SelectedTabId != source.Tab)
                {
                    if (!ReferenceEquals(chrome.ObserveOriginalAppContent(source.Tab), source.Session))
                    {
                        activity.Report("The original tab has closed.");
                        return;
                    }
                    await chrome.SelectTabAsync(source.Tab, token);
                    if (chrome.State.SelectedTabId != source.Tab || !activity.Issued(row) ||
                        await ReobserveActorAsync(actor, token) != ActorAdmissionStatus.Current ||
                        !activity.Issued(row) || chrome.State.SelectedTabId != source.Tab) return;
                }
                var operation = NativeAppContentRegistry.ControlModelWork(chrome, actor, source, command, token);
                if (operation is null)
                {
                    activity.Report("That activity has changed. Check the list again.");
                    return;
                }
                // A resumed continuation may run for minutes. Its own retained
                // observation drives the row and must outlive this menu.
                if (command == ModelWorkCommand.Resume)
                    _ = Track(ObserveModelResumeAsync(operation, activity));
                else
                    await operation;
                if (command == ModelWorkCommand.Open && activity.Issued(row)) HideSharedPanel();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error)
            {
                System.Diagnostics.Trace.TraceWarning("Model control failed: {0}", error.GetType().Name);
                activity.Report("Couldn’t complete the action. Open the session to check its status.");
            }
            finally { activity.Refresh(); }
        }

        private static async Task ObserveModelResumeAsync(Task original, HomeModelActivity activity)
        {
            try { await original; }
            catch (Exception error)
            {
                // The original page separately retains the actual lifecycle
                // and failure. This only reports it to a still-open observer.
                System.Diagnostics.Trace.TraceWarning("Task continuation failed: {0}", error.GetType().Name);
                activity.Report("Couldn’t resume this task. Open the session to check it.");
            }
            finally { activity.Refresh(); }
        }
    }
}
#endif
