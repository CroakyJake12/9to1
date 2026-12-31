#if !ANDROID
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Haven.Application;
using Haven.Browser;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using Haven.Desktop.Views.Pages.Work;
using HavenOS.Apps.Browse;
using HavenOS.Apps.Canvas;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop;

public sealed partial class App
{
    internal sealed partial class UnifiedWorkspaceHost
    {
        private sealed partial class SharedHostContext : IBrowseAskHost
        {
            private sealed record AppSource(Guid TabId, AppContentAddress Address, string Title,
                WeakReference<IBrowseAppContentSession> Owner, string? DocumentId, string? SelectionId,
                CanvasHostSurface.SavedContext? Drawing = null)
                : BrowseAskReference($"tab-{TabId:N}", Title, "App tab");

            private sealed record FileSource(string Path, string Name, long Length, DateTime LastWrite)
                : BrowseAskReference($"file-{Guid.NewGuid():N}", Name, "File");

            private sealed record ActionSource(CapabilityDefinition Definition)
                : BrowseAskReference($"action-{Definition.Id:N}", Definition.Name,
                    Definition.IsBuiltIn ? "Action" : "Connector");

            public string? MentionQuery(string text) =>
                ChatMentionQueryParser.TryParse(text, text.Length, out var mention) ? mention.Query : null;

            private bool Current(BrowseTabSnapshot original) =>
                _host.IsCurrent && _host._chrome is { } chrome && original.Privacy == BrowserTabPrivacy.Standard &&
                _host._actor?.ProfileId == original.ProfileId && chrome.State.SelectedTabId == original.Id &&
                chrome.State.SelectedTab.Address == original.Address;

            private static BrowseAppContentRequest Request(BrowseTabSnapshot tab) =>
                new(tab.Id, tab.Address, tab.ProfileId, tab.Privacy);

            public BrowseAskReference? CurrentApp(BrowseTabSnapshot tab)
            {
                Dispatcher.UIThread.VerifyAccess();
                if (_host._chrome is not { } chrome || tab.Privacy != BrowserTabPrivacy.Standard ||
                    tab.ProfileId != _host._actor?.ProfileId || tab.Address.Namespace != AppContentNamespace.NativeApp ||
                    tab.EngineState != BrowseEngineState.NativeApp ||
                    chrome.ObserveOriginalAppContent(tab.Id) is not { IsPublicationCurrent: true } owner)
                    return null;
                var live = _host.CaptureWorkDocument(tab);
                var drawing = tab.Address.Authority == "canvas" && owner is IBrowseNativeAppContentSession original &&
                    original.OriginalNativeView is CanvasHostSurface surface ? surface.ObserveSavedContext() : null;
                var label = drawing is not null ? $"{drawing.File.Title} · saved summary" :
                    live is { HasLiveContent: true }
                    ? $"{live.AppLabel} · {(live.SelectionKind is "slide" or "text" or "cells" ? live.SelectionLabel : live.DocumentTitle)}"
                    : $"{tab.Title} · tab title";
                return new AppSource(tab.Id, tab.Address, label, new(owner), live?.DocumentId, live?.SelectionId, drawing);
            }

            public async Task<IReadOnlyList<BrowseAskReference>> DiscoverAsync(BrowseTabSnapshot tab, CancellationToken token)
            {
                if (!Current(tab)) return [];
                await _host.AdmitHomeAsync(Request(tab), token);
                var registry = _host._services.GetRequiredService<CapabilityRegistryService>();
                var platform = OperatingSystem.IsWindows() ? CapabilityPlatform.Windows : CapabilityPlatform.Linux;
                var capabilities = await registry.DiscoverAsync(platform, token);
                await _host.AdmitHomeAsync(Request(tab), token);
                if (!Current(tab)) return [];
                var rows = _host._chrome!.State.Tabs.Select(CurrentApp).OfType<BrowseAskReference>().ToList();
                rows.AddRange(capabilities.Where(item => item.IsEnabled && item.IsAttachable &&
                    item.Availability is CapabilityAvailability.Available or CapabilityAvailability.PermissionRequired)
                    .Select(item => new ActionSource(item)));
                return rows;
            }

            public async Task<IReadOnlyList<BrowseAskReference>> PickFilesAsync(BrowseTabSnapshot tab, CancellationToken token)
            {
                if (!Current(tab)) return [];
                await _host.AdmitHomeAsync(Request(tab), token);
                if (!Current(tab)) return [];
                var picked = await _host._actualWindow.StorageProvider.OpenFilePickerAsync(
                    new FilePickerOpenOptions { Title = "Add files to your question", AllowMultiple = true });
                try
                {
                    await _host.AdmitHomeAsync(Request(tab), token);
                    if (!Current(tab)) return [];
                    var result = new List<BrowseAskReference>();
                    foreach (var file in picked)
                    {
                        var path = file.TryGetLocalPath();
                        if (path is null) throw new IOException("Choose a local file.");
                        var info = new FileInfo(path);
                        if (!info.Exists || info.LinkTarget is not null) throw new IOException("Choose an available file.");
                        result.Add(new FileSource(info.FullName, info.Name, info.Length, info.LastWriteTimeUtc));
                    }
                    return result;
                }
                finally { foreach (var item in picked) item.Dispose(); }
            }

            private WorkDocumentSnapshot? ResolveApp(AppSource source)
            {
                Dispatcher.UIThread.VerifyAccess();
                var chrome = _host._chrome ?? throw new InvalidOperationException("The workspace is closed.");
                var tab = chrome.State.Tabs.FirstOrDefault(t => t.Id == source.TabId);
                if (tab is null || tab.Address != source.Address || tab.ProfileId != _host._actor?.ProfileId ||
                    tab.Privacy != BrowserTabPrivacy.Standard || !source.Owner.TryGetTarget(out var owner) ||
                    !ReferenceEquals(owner, chrome.ObserveOriginalAppContent(tab.Id)) || !owner.IsPublicationCurrent)
                    throw new UnauthorizedAccessException("A referenced tab is no longer available.");
                var snapshot = _host.CaptureWorkDocument(tab);
                if (snapshot?.DocumentId != source.DocumentId || snapshot?.SelectionId != source.SelectionId)
                    throw new UnauthorizedAccessException("The selected item changed. Choose the reference again.");
                return snapshot;
            }

            private async Task<ChatAppReference> BindAppAsync(AppSource source, AuthenticatedResourceActor actor, CancellationToken caller)
            {
                var snapshot = ResolveApp(source);
                if (source.Drawing is { } expected)
                {
                    if (!source.Owner.TryGetTarget(out var owner) || owner is not IBrowseNativeAppContentSession native ||
                        native.OriginalNativeView is not CanvasHostSurface canvas ||
                        await canvas.ReadSavedSummaryAsync(expected, caller) is not { } summary)
                        throw new UnauthorizedAccessException("This drawing needs a fresh selection.");
                    return BlitzWorkReference.Bind(new ChatAppReference(source.TabId, source.Title, expected.Revision.ToString("N"), summary, async token =>
                    {
                        if (await _host.ObserveActorAsync(token).ConfigureAwait(false) != actor)
                            throw new UnauthorizedAccessException("The profile changed. Choose the drawing again.");
                        var read = await Dispatcher.UIThread.InvokeAsync<Task<string?>>(() =>
                        {
                            token.ThrowIfCancellationRequested();
                            ResolveApp(source);
                            return canvas.ReadSavedSummaryAsync(expected, token);
                        }).GetTask().ConfigureAwait(false);
                        if (await read.ConfigureAwait(false) != summary)
                            throw new UnauthorizedAccessException("This drawing changed. Attach it again.");
                    }), "canvas", source.Owner);
                }
                var text = snapshot is { HasLiveContent: true } document
                    ? string.IsNullOrWhiteSpace(document.SelectionExcerpt) ? document.DocumentContent : document.SelectionExcerpt
                    : source.Title;
                var excerpt = text.Length <= 6000 ? text : text[..6000] + "…";
                var reference = snapshot?.SelectionId ?? source.TabId.ToString("N");
                return BlitzWorkReference.Bind(new ChatAppReference(source.TabId, source.Title, reference, excerpt, async token =>
                {
                    if (await _host.ObserveActorAsync(token).ConfigureAwait(false) != actor)
                        throw new UnauthorizedAccessException("The profile changed. Choose the reference again.");
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        token.ThrowIfCancellationRequested();
                        if (ResolveApp(source) != snapshot)
                            throw new UnauthorizedAccessException("The attached item changed. Reattach it before sending.");
                    });
                }), snapshot?.App, source.Owner);
            }

            internal async Task<ChatAppReference> CaptureWorkReferenceAsync(BrowseTabSnapshot tab, CancellationToken token)
            {
                if (!Current(tab) || _host._actor is not { } actor) throw new UnauthorizedAccessException();
                await _host.AdmitHomeAsync(Request(tab), token);
                if (!Current(tab) || CurrentApp(tab) is not AppSource source ||
                    source.Drawing == null && _host.CaptureWorkDocument(tab) is not { HasLiveContent: true })
                    throw new UnauthorizedAccessException();
                return await BindAppAsync(source, actor, token);
            }

            public async Task<string?> AskAsync(BrowseTabSnapshot tab, string prompt,
                IReadOnlyList<BrowseAskReference> references, CancellationToken token)
            {
                Dispatcher.UIThread.VerifyAccess();
                if (!Current(tab) || _host._chrome is not { } chrome || _host._actor is not { } actor)
                    return "Select the original tab to send this question.";
                var owner = chrome.ObserveOriginalAppContent(tab.Id);
                bool IsOriginCurrent() => Current(tab) && ReferenceEquals(owner, chrome.ObserveOriginalAppContent(tab.Id))
                    && (owner is null || owner.IsPublicationCurrent);
                await _host.AdmitHomeAsync(Request(tab), token);
                if (!IsOriginCurrent()) return "This tab changed. Review the question before sending.";
                var apps = new List<ChatAppReference>();
                var files = new List<string>();
                var capabilities = new List<CapabilityDefinition>();
                try
                {
                    foreach (var item in references)
                    {
                        switch (item)
                        {
                            case AppSource app:
                                apps.Add(await BindAppAsync(app, actor, token));
                                break;
                            case FileSource file:
                                var info = new FileInfo(file.Path);
                                if (!info.Exists || info.LinkTarget is not null || info.Length != file.Length ||
                                    info.LastWriteTimeUtc != file.LastWrite)
                                    return $"{file.Label} changed or moved. Choose it again.";
                                if (!files.Contains(file.Path)) files.Add(file.Path);
                                break;
                            case ActionSource action:
                                capabilities.Add(action.Definition);
                                break;
                            default: return "Choose the reference again from the current list.";
                        }
                    }
                }
                catch (UnauthorizedAccessException) { return "A referenced tab changed or closed. Remove it or choose it again."; }
                AppContentAddress destination;
                try { destination = await _host.CreateChatDraftAsync(Request(tab), prompt, IsOriginCurrent, token); }
                catch (UnauthorizedAccessException)
                {
                    return "Check your profile and review Spaces storage in Settings → Security & Privacy → Permissions. Your question is still here.";
                }
                // Once the draft is durable, never reissue the question from
                // recovery or a restored URL. Only this live selection can send.
                if (!IsOriginCurrent()) return "The question was saved in Spaces. Open it there to continue.";
                var result = await chrome.OpenContentAsync(destination, true, tab.Id, token);
                var chat = result.SelectedTab;
                if (chat.Address != destination || chat.Privacy != BrowserTabPrivacy.Standard || chat.ProfileId != actor.ProfileId ||
                    chrome.ObserveOriginalAppContent(chat.Id) is not { IsPublicationCurrent: true } session)
                    return "The draft is saved in Spaces. Reopen it there to send.";
                var conversationId = Guid.ParseExact(destination.ResourceSegments[^1], "D");
                await NativeAppContentRegistry.DeliverAskAsync(session, chat, actor, conversationId,
                    prompt, apps, files, capabilities, () => _host.IsCurrent && chrome.State.SelectedTabId == chat.Id &&
                        ReferenceEquals(chrome.ObserveOriginalAppContent(chat.Id), session), token);
                return null;
            }
        }
    }
}
#endif
