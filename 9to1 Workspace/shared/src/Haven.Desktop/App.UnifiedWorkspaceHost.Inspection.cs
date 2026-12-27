#if !ANDROID
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Browser;
using Haven.Core;
using Haven.Desktop.DeveloperTools;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Home;
using HavenOS.Apps.Browse;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop;

public sealed partial class App
{
    internal sealed partial class UnifiedWorkspaceHost
    {
        private InspectorDock? _inspector;

        private void BindDocumentInspector()
        {
            if (Content is not Control frame || _shellLoader == null || _actor == null || _workspace == null ||
                _homeTheme == null || _shellBindings == null ||
                FindNamedContainer(frame, "inspector-dock") is not { } dock ||
                FindNamedContainer(frame, "inspection-guide") is not { } guide) return;
            var paints = new HavenLayoutPreferences<PaintLibrary>(_services.GetRequiredService<IVersionedSettingsStore>(),
                _actor.ProfileId, "paints", ObserveAppearanceAuthorityAsync, EnsureLayoutStoreAsync,
                new([]), PaintLibrary.IsValid);
            _inspector = new InspectorDock(_actualWindow, dock, guide, _homeTheme.Context,
                LocateTarget, ObserveAppearanceAuthorityAsync, paints,
                () => _shellBindings.UpdateInspector(), message => PublishSharedRefusal("DocumentInspector", message));
            _actualWindow.BindInspector(InspectKeyDown);
            _actualWindow.AddHandler(BrowseInspectEventArgs.InspectEvent, InspectFromPage);
            _workspace.BindDocumentTools(CanInspect, (tabId, token) => InspectCurrentAsync(tabId, false, null, token));
            _inspector.PageChanged();
        }

        private Task RetireDocumentInspector()
        {
            if (_inspector is not { } inspector) return Task.CompletedTask;
            _actualWindow.UnbindInspector(InspectKeyDown);
            _actualWindow.RemoveHandler(BrowseInspectEventArgs.InspectEvent, InspectFromPage);
            _workspace?.ReleaseDocumentTools();
            _inspector = null;
            return inspector.FinishAsync();
        }

        private bool CanInspect(BrowseTabSnapshot tab)
        {
            if (!IsCurrent || _actor == null || _actor.ProfileId != tab.ProfileId || _inspector == null ||
                tab.EngineState is BrowseEngineState.Crashed or BrowseEngineState.Unsupported or BrowseEngineState.AwaitingChoice)
                return false;
            var address = tab.Address;
            if (address.IsWeb)
                return address.WebUri is { Scheme: "http" or "https", UserInfo.Length: 0 } && tab.EngineState == BrowseEngineState.Ready;
            if (tab.NativePage != BrowserNativePage.None)
                return tab.NativePage is BrowserNativePage.History or BrowserNativePage.Bookmarks or BrowserNativePage.Downloads;
            if (HomeSettingsCatalog.IsSettingsAddress(address) || HomeSettingsCatalog.IsNewTabCustomisationAddress(address) ||
                address.Authority is "settings" or "account" or "devtools" or "inspector" ||
                address.ResourceSegments.Any(s => s.Equals("settings", StringComparison.OrdinalIgnoreCase) ||
                    s.Equals("devtools", StringComparison.OrdinalIgnoreCase))) return false;
            return address.Namespace == AppContentNamespace.NativeApp ||
                address.Namespace == AppContentNamespace.Browse && address.Authority is "home" or "newtab";
        }

        private InspectorTarget? LocateTarget()
        {
            Dispatcher.UIThread.VerifyAccess();
            if (!IsCurrent || _scene == null || _chrome is not { } chrome ||
                _workspace is not { IsOriginalPublicationCurrent: true } workspace) return null;
            var tab = workspace.State.SelectedTab;
            if (!CanInspect(tab) || chrome.State.SelectedTabId != tab.Id ||
                chrome.State.SelectedTab.Address != tab.Address || chrome.State.SelectedTab.Privacy != tab.Privacy) return null;
            Control root;
            object owner;
            IBrowseDocumentInspector? browser = null;
            string scope;
            string label;
            if (tab.Address.WebUri is { } url && tab.Address.IsWeb)
            {
                if (chrome.ObserveOriginalEngine(tab.Id) is not IBrowseNativeEngineTab engine) return null;
                owner = engine;
                root = engine.OriginalNativeView;
                browser = engine as IBrowseDocumentInspector;
                scope = url.GetLeftPart(UriPartial.Authority);
                label = scope;
            }
            else if (tab.NativePage != BrowserNativePage.None)
            {
                var id = tab.NativePage switch
                {
                    BrowserNativePage.History => "BrowseHistoryPage",
                    BrowserNativePage.Bookmarks => "BrowseBookmarksPage",
                    BrowserNativePage.Downloads => "BrowseDownloadsPage",
                    _ => null
                };
                if (id == null || _scene.GetVisualDescendants().OfType<CuiContainerControl>()
                    .FirstOrDefault(c => c.Name == id && c.IsEffectivelyVisible) is not { } page) return null;
                // The shared title belongs to this utility page. It is safe to
                // include while this exact authorised page is visible. Never
                // include the adjacent navigation, chrome, or settings body.
                root = page.GetVisualAncestors().OfType<CuiContainerControl>()
                    .FirstOrDefault(c => c.Name == "BrowseUtilityBody") ?? page;
                owner = workspace;
                scope = "browse://" + tab.Address.Authority;
                label = scope;
            }
            else
            {
                if (chrome.ObserveOriginalAppContent(tab.Id) is not IBrowseNativeAppContentSession { IsPublicationCurrent: true } app)
                    return null;
                owner = app;
                root = app.OriginalNativeView;
                var address = tab.Address;
                scope = (address.Namespace == AppContentNamespace.NativeApp ? "9to1://" : "browse://") + address.Authority;
                if (address.Authority is "home" or "newtab" && address.ResourceSegments.Count > 0)
                    scope += "/" + address.ResourceSegments[0];
                label = scope;
            }
            // The shell, its popup roots and this dock are never inspection roots.
            if (root is TopLevel || !root.IsEffectivelyVisible || !root.IsAttachedToVisualTree() ||
                !root.GetVisualAncestors().Contains(_scene) || !InspectorTarget.Allowed(root)) return null;
            return new(tab.Id, tab.ProfileId, tab.Privacy, tab.Address, tab.Engine, root, owner, browser, scope, label);
        }

        private void InspectKeyDown(object? sender, KeyEventArgs args)
        {
            if (!IsCurrent || args.Handled || _inspector == null || _workspace is not { IsReady: true } workspace ||
                _shellBindings?.HasOpenPanel == true) return;
            if (args.Key == Key.Escape && _inspector.CancelPicking())
            { args.Handled = true; return; }
            var pick = args.Key == Key.C && args.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift);
            if (!pick && (args.Key != Key.F12 || args.KeyModifiers != KeyModifiers.None)) return;
            args.Handled = true;
            if (pick && _inspector.ContainsSource(args.Source)) return;
            if (_inspector.Visible && !pick) { _inspector.Hide(); return; }
            if (workspace.IsActionAvailable("9to1.Browse.DevTools") != true)
            {
                PublishSharedRefusal("InspectorUnavailable", "Choose a webpage or app. Settings and the Haven shell are protected.");
                return;
            }
            Track(InspectCurrentAsync(workspace.State.SelectedTabId, pick, null, _windowLifetime));
        }

        private void InspectFromPage(object? sender, BrowseInspectEventArgs args)
        {
            if (!IsCurrent || _workspace?.IsActionAvailable("9to1.Browse.DevTools") != true ||
                LocateTarget() is not { IsWeb: true } current || !ReferenceEquals(current.Root, args.Source)) return;
            args.Handled = true;
            var extent = current.Root.Bounds.Size;
            if (extent.Width <= 0 || extent.Height <= 0) return;
            var ratio = new Point(args.Position.X / extent.Width, args.Position.Y / extent.Height);
            Track(InspectCurrentAsync(current.Tab, false, ratio, _windowLifetime));
        }

        private Task InspectCurrentAsync(Guid tab, bool pick, Point? point, CancellationToken token)
        {
            if (_inspector == null || _shellBindings?.HasOpenPanel == true ||
                LocateTarget() is not { } target || target.Tab != tab)
            {
                PublishSharedRefusal("InspectorUnavailable", "Select visible page content to inspect.");
                return Task.CompletedTask;
            }
            return _inspector.OpenAsync(target, pick, point, token);
        }
    }
}
#endif
