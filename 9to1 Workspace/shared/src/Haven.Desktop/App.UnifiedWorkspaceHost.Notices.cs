#if !ANDROID
using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop;

public sealed partial class App
{
    internal sealed partial class UnifiedWorkspaceHost
    {
        private void OnNotificationChanged(object? sender, Haven.Core.HavenNotification item) => RefreshNotificationsUnread();

        private void OnTabCloseDeclined(Guid tab) =>
            NotifyWorkspace("Tab still open", "Return to the tab to finish any pending changes or review.", tab);

        private void OnSceneActionNotice(CuiActionFailure failure)
        {
            if (failure.Cancelled || !IsCurrent) return;
            var (title, detail) = failure.Command switch
            {
                "9to1.Browse.CloseTab" or "9to1.Browse.CloseTabRow" =>
                    ("Couldn’t finish closing a tab", "Check the tab for unsaved work before trying again."),
                "9to1.Browse.SelectTab" or "9to1.Browse.Navigate" =>
                    ("Couldn’t open that location", "Check the address or try again from the original tab."),
                _ => ("Action interrupted", "Check your changes before trying again.")
            };
            NotifyWorkspace(title, detail);
        }

        private void NotifyWorkspace(string title, string detail, Guid? source = null)
        {
            Dispatcher.UIThread.VerifyAccess();
            if (!IsCurrent || _actor is not { } actor || _chrome is not { } chrome) return;
            _shellBindings?.ShowNotice(title, detail);
            var tab = chrome.State.Tabs.FirstOrDefault(item => item.Id == (source ?? chrome.State.SelectedTabId));
            if (tab is null || tab.Privacy != BrowserTabPrivacy.Standard || tab.ProfileId != actor.ProfileId ||
                _services.GetService<HavenNotificationService>() is not { } service) return;

            // Only fixed product copy is retained. Never include the control
            // argument, exception, address, document name or private tab state.
            var now = DateTimeOffset.UtcNow;
            var notification = new Haven.Core.HavenNotification(Guid.NewGuid(), Haven.Core.HavenNotificationKind.Failure,
                Haven.Core.HavenNotificationPriority.Warning, "haven.workspace", "Haven", title, detail,
                false, false, false, true, null, new Haven.Core.HavenNavigationTarget(TabId: source), [], now, now);
            _ = AdmitOriginal(async () =>
            {
                try
                {
                    if (!IsCurrent || _actor != actor ||
                        await ReobserveActorAsync(actor, ModelProjectionToken) != ActorAdmissionStatus.Current ||
                        !IsCurrent || _actor != actor) return false;
                    await service.PublishAsync(notification, ModelProjectionToken);
                    return true;
                }
                catch (OperationCanceledException) when (!IsCurrent) { return false; }
                catch (Exception error)
                {
                    System.Diagnostics.Trace.TraceWarning("Workspace notification could not be saved: {0}", error.GetType().Name);
                    return false;
                }
            });
        }

        private sealed partial class SharedPanelShellBindings
        {
            private string? _noticeTitle, _noticeDetail;
            private DispatcherTimer? _noticeTimer;

            internal void ShowNotice(string title, string detail)
            {
                if (_hasOpenPanel) return;
                _noticeTimer?.Stop();
                _noticeTitle = title;
                _noticeDetail = detail;
                Notify("NoticeTitle");
                Notify("NoticeDetail");
                Notify("HasTabNotice");
                var next = _noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
                next.Tick += (_, _) =>
                {
                    next.Stop();
                    if (ReferenceEquals(next, _noticeTimer)) ClearNotice();
                };
                next.Start();
            }

            private void ClearNotice()
            {
                _noticeTimer?.Stop();
                _noticeTimer = null;
                if (_noticeTitle is null) return;
                _noticeTitle = _noticeDetail = null;
                Notify("HasTabNotice");
            }
        }
    }
}
#endif
