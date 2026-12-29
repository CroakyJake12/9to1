#if !ANDROID
using Avalonia.Threading;
using CakeOS.Apps.Boards.App;
using HavenOS.Home;
using Haven.Application;
using Haven.Browser;
using Haven.Core;
using Haven.Desktop.Services;
using HavenOS.Apps.Browse;
using HavenOS.Files.NativeHost;
using HavenOS.Files.NativeUI;
using HavenOS.Home.NativeUI;
using HavenOS.Home.PermissionsTrustNotifications;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop;

public sealed partial class App
{
    internal sealed partial class UnifiedWorkspaceHost
    {
        // This pure projection names only the original saved folder. The same
        // canonical Files factory still observes the authenticated actor, store,
        // folder and actual publication lifetime; the URI conveys no authority.
        private AppContentAddress? ResolveMissingSavedBoardFolder(BrowseAppContentRequest origin,
            AuthenticatedResourceActor originalActor)
        {
            if (!IsCurrent || _actor != originalActor || origin.ProfileId != originalActor.ProfileId ||
                origin.Privacy != BrowserTabPrivacy.Standard || origin.Address.Namespace != AppContentNamespace.NativeApp ||
                origin.Address.Authority != BoardsBrowseAppContentAddress.Authority ||
                origin.Address.ResourceSegments is not (["files-open", ..] or ["files-edit", ..]))
                return null;
            BoardsBrowseAppContentAddress saved;
            try { saved = BoardsBrowseAppContentAddress.Parse(origin.Address); }
            catch (FormatException) { return null; }
            if (saved.ReadToken is not null || saved.FileId is null || saved.RevisionId is null ||
                saved.StoreId is not { } store || saved.ParentFolderId is not { } folder) return null;
            return FilesBrowseAppContentAddress.For(store, folder);
        }

        private async Task<IReadOnlyList<RecentBoardCard>> ReadRecentFilesBoardsAsync(
            BrowseAppContentRequest origin, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var actor = _actor ?? throw new UnauthorizedAccessException("The original Boards profile is unavailable.");
            if (origin.Privacy != BrowserTabPrivacy.Standard || actor.ProfileId != origin.ProfileId ||
                origin.Address.Authority != "boards") throw new UnauthorizedAccessException("Use the original Boards tab.");
            var browser = _services.GetRequiredService<FilesNativeBrowserService>();
            var reads = _boardReadSource;
            if (reads is null || !browser.HasOriginalBoardDocumentReadOwner) return [];
            bool Current() => IsCurrent && !token.IsCancellationRequested && _actor == actor;
            void Own(Action body) => CloudflareOriginalExecutionGuard.InvokeOriginal(this,
                () => { DemandCurrent(); body(); return true; });
            await using var source = new NativeHomeFilesLibrarySource(browser, actor, _home.StateStore,
                ObserveAppearanceAuthorityAsync, Own, Current, reads);
            try
            {
                var cards = new List<RecentBoardCard>();
                var library = await source.SearchAsync(new HomeLibraryQuery(OwnerApp: "files"), token).ConfigureAwait(false);
                foreach (var item in library.Where(item => item.OpenLink.TargetRouteId == "files.board")
                             .OrderByDescending(item => item.LastModified).Take(24))
                {
                    var target = await source.ResolveOriginalOpenTargetAsync(item.OpenLink, token).ConfigureAwait(false);
                    if (target?.FileId is not { } file || target.RevisionId is not { } revision) continue;
                    var location = new BoardsBrowseAppContentAddress(null, target.StoreId, target.FolderId, file,
                        revision, Writable: _boardWriteSource is not null);
                    var title = item.DisplayName.EndsWith(".9to1board", StringComparison.OrdinalIgnoreCase)
                        ? item.DisplayName[..^".9to1board".Length] : item.DisplayName;
                    // Never put managed metadata into the local path catalogue.
                    cards.Add(new RecentBoardCard("files/" + item.ArtifactId, "", title, "Files  ·  " + item.Location,
                        item.LastModified, true, "boards")
                    {
                        OpenRegisteredAsync = ct => OpenRecentFilesBoardAsync(origin, location, ct)
                    });
                }
                await source.RevalidateAsync(token).ConfigureAwait(false);
                return cards;
            }
            catch (Exception cause) when (source.RequiresWorkspaceSetup && source.IsExpectedRefusal(cause))
            {
                // A profile can still open its local drafts before Files is set up.
                return [];
            }
        }

        private readonly HashSet<(Guid Tab, string Location)> _openingRecentBoards = [];

        private async Task OpenRecentFilesBoardAsync(BrowseAppContentRequest origin,
            BoardsBrowseAppContentAddress location, CancellationToken token)
        {
            Dispatcher.UIThread.VerifyAccess();
            var key = (origin.TabId, location.ForRestoration().Value);
            // A double-click is one open intent. The first gesture retains
            // the exact admission and navigation until they have both settled.
            if (!_openingRecentBoards.Add(key)) return;
            try { await OpenOneRecentBoardAsync(origin, location, token); }
            finally { _openingRecentBoards.Remove(key); }
        }

        private async Task OpenOneRecentBoardAsync(BrowseAppContentRequest origin,
            BoardsBrowseAppContentAddress location, CancellationToken token)
        {
            Dispatcher.UIThread.VerifyAccess();
            DemandCurrent();
            var chrome = _chrome ?? throw new InvalidOperationException("The Boards tab is unavailable.");
            var current = chrome.ObserveOriginalAppContent(origin.TabId);
            if (current is not { IsPublicationCurrent: true } || origin.ProfileId != _actor?.ProfileId ||
                current.Address != origin.Address || origin.Privacy != BrowserTabPrivacy.Standard)
                throw new UnauthorizedAccessException("The original Boards tab has changed.");
            var admission = AdmitHomeAsync(origin, token);
            _ = Track(admission);
            await admission;
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(current, chrome.ObserveOriginalAppContent(origin.TabId)) || !current.IsPublicationCurrent)
                throw new UnauthorizedAccessException("Return to the original Boards tab.");
            // Reuse an already-open revision, including its in-memory edits. Otherwise
            // request ordinary fresh Home admission, with no stored read/write lease.
            var address = location.ForRestoration();
            foreach (var tab in chrome.State.Tabs)
            {
                if (tab.ProfileId != origin.ProfileId || tab.Privacy != origin.Privacy ||
                    tab.Address.Namespace != AppContentNamespace.NativeApp || tab.Address.Authority != "boards") continue;
                BoardsBrowseAppContentAddress parsed;
                try { parsed = BoardsBrowseAppContentAddress.Parse(tab.Address); }
                catch (FormatException) { continue; }
                if (location.IdentifiesSameFileRevision(parsed)) { address = tab.Address; break; }
            }
            if (_workspace is null || !_workspace.TryQueueNavigationOriginal(
                new(origin.TabId, address, OpenInNewTab: true), admission, out var navigation) || navigation is null)
            {
                // The workspace admitted no navigation. A busy tab is not
                // a failed operation for the board's close owner to join.
                NotifyWorkspace("Board not opened", "Another tab is still opening. Try the board again in a moment.", origin.TabId);
                return;
            }
            _ = Track(navigation);
            await navigation;
        }

        private IFilesNativeBoardOpenHost CreateFilesBoardOpenHost(BrowseAppContentRequest request,
            FilesNativeBrowserService browser, AuthenticatedResourceActor actor)
        {
            DemandCurrent();
            if (_actor != actor || request.ProfileId != actor.ProfileId ||
                request.Privacy != BrowserTabPrivacy.Standard || request.TabId == Guid.Empty ||
                !ReferenceEquals(browser, _services.GetRequiredService<FilesNativeBrowserService>()))
                throw new UnauthorizedAccessException("Files must open Boards through the original tab, profile and service graph.");
            var reads = _boardReadSource ?? throw new UnauthorizedAccessException("The original Files board reader is unavailable.");
            var approvals = _services.GetService<HomeNativeApprovalWindowOwner>();
            if (approvals is not null && !approvals.IsBoundToOriginalComposition(_home))
                throw new UnauthorizedAccessException("Retain the original Home review-window owner.");

            // Prepared leases move to the same window's existing Boards registry. They
            // cannot borrow the originating Files view's shorter presentation lifetime.
            bool Alive() => IsCurrent;
            void HostScope(Action body) => CloudflareOriginalExecutionGuard.InvokeOriginal(this,
                () => { DemandCurrent(); body(); return true; });
            void Retain(Task actual) { _ = Track(actual); }
            Task? Queue(AppContentAddress address, Task originalSettlement)
            {
                DemandCurrent();
                if (OriginalClose is not null || _workspace is not { } workspace ||
                    !workspace.TryQueueNavigationOriginal(new(request.TabId, address, OpenInNewTab: true),
                        originalSettlement, out var navigation)) return null;
                return navigation;
            }
            return new NativeFilesBoardOpenHost(browser, actor, reads,
                approvals is null ? null : _boardWriteSource, Alive, ObserveAppearanceAuthorityAsync,
                approvals is null ? null : (authorization, token) => PresentBoardReviewAsync(approvals, authorization, token),
                HostScope, Retain, Queue);
        }
    }
}
#endif
