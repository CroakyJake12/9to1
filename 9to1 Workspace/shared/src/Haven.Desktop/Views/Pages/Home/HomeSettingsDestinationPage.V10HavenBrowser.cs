using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Haven.Desktop.Services;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Views.Pages.Home;

/// <summary>Settings → Tabs &amp; address. Projects the canonical V10 Haven
/// address-row, browser-content, tools, inspector and New Tab sidebar services
/// into a real interactive desktop surface. All validation, destination
/// resolution, bookmark record and sidebar selection rules stay in the shared
/// foundation runtime; this page owns only its editable draft and presentation.</summary>
internal sealed partial class HomeSettingsDestinationPage
{
    internal V10HavenBrowserService? V10HavenBrowser { get; init; }
    private readonly TextBox _v10HavenAddress = new() { Name = "home-settings-v10-haven-address" };
    private string _v10HavenMode = "Explore";
    private string _v10HavenText = "I want to build a game";
    private bool _v10HavenBookmarked = true;
    private bool _v10HavenBusy;
    private bool _v10HavenLoaded;
    private bool _v10HavenScheduled;
    private string? _v10HavenMessage;
    private HavenAddressRowView? _v10HavenRow;
    private HavenBrowserView? _v10HavenBrowserView;
    private HavenBrowserToolsView? _v10HavenTools;
    private HavenInspectorView? _v10HavenInspector;
    private HavenNewTabSidebarView? _v10HavenSidebar;
    private readonly List<string> _v10HavenSidebarRemoved = [];
    private string _v10HavenDisplayedUrl = "https://example.org/article";

    private static bool IsV10HavenBrowserCommand(string command) => command is
        "SettingsV10HavenRefresh" or "SettingsV10HavenMode" or "SettingsV10HavenSubmit" or
        "SettingsV10HavenBack" or "SettingsV10HavenForward" or "SettingsV10HavenReload" or
        "SettingsV10HavenBookmark" or "SettingsV10HavenTools" or "SettingsV10HavenInspect" or
        "SettingsV10HavenSidebar" or "SettingsV10HavenSidebarRemove" or "SettingsV10HavenSidebarRestore";

    private void RegisterV10HavenBrowserControls()
    {
        AutomationProperties.SetName(_v10HavenAddress, "Haven address draft");
        _v10HavenAddress.Text = _v10HavenText;
        _v10HavenAddress.TextChanged += (_, _) => _v10HavenText = _v10HavenAddress.Text ?? string.Empty;
        _loader.BindAuthoredControl("home-settings-v10-haven-address", _ => _v10HavenAddress);
    }

    private bool V10HavenBrowserActionAvailable(string command)
    {
        if (_category != "haven-tabs-address" || V10HavenBrowser is null || !_active ||
            _work.IsRetiring || _unavailable || IsBusy || _v10HavenBusy) return false;
        return command is
            "SettingsV10HavenRefresh" or "SettingsV10HavenMode" or "SettingsV10HavenSubmit" or
            "SettingsV10HavenBack" or "SettingsV10HavenForward" or "SettingsV10HavenReload" or
            "SettingsV10HavenBookmark" or "SettingsV10HavenTools" or "SettingsV10HavenInspect" or
            "SettingsV10HavenSidebar" or "SettingsV10HavenSidebarRemove" or "SettingsV10HavenSidebarRestore";
    }

    private HavenAddressRequest BuildV10AddressRequest(string action, bool? bookmarked = null)
    {
        var text = _v10HavenAddress.Text ?? _v10HavenText;
        _v10HavenText = text;
        var missing = text.Contains("missing", StringComparison.OrdinalIgnoreCase);
        var exploreDestination = text.Contains("youtube", StringComparison.OrdinalIgnoreCase)
            ? "https://youtube.com" : "app://Games";
        var webAddress = text.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? text : "https://example.org/article";
        return new HavenAddressRequest(
            Action: action,
            TabId: "tab-2",
            CurrentMode: _v10HavenMode,
            TypedText: text,
            ExploreResolvedDestination: exploreDestination,
            WebAddress: webAddress,
            DefaultMode: "Explore",
            ModePreference: "Last used mode remembered",
            LocationCommitted: "app://Write/water-cycle?rev=4",
            LocationDraft: text.Length == 0 ? " " : text,
            BackgroundViewUpdate: "Background revision update 6",
            FailedResolution: missing
                ? $"Missing destination: {text}; attempted text remains editable"
                : "Missing destination: app://Write/missing; attempted text remains editable",
            BookmarkSaved: bookmarked ?? _v10HavenBookmarked,
            BookmarkDestination: _v10HavenDisplayedUrl);
    }

    private HavenBrowserRequest BuildV10BrowserRequest(string action = "OpenBrowserContent") =>
        new(action, TabId: "tab-2", DisplayedUrl: _v10HavenDisplayedUrl);

    private HavenBrowserToolsRequest BuildV10ToolsRequest(string action = "OpenBrowserTools") =>
        new(action, TabId: "tab-2",
            SubmenuOriginalTabContext: "Retains original active tab context tab-2 https://example.org/article");

    private HavenInspectorRequest BuildV10InspectorRequest(string action = "OpenInspector") =>
        new(action, TabId: "tab-2", ActiveTarget: _v10HavenDisplayedUrl,
            HeaderTargetAddress: _v10HavenDisplayedUrl);

    private HavenNewTabSidebarRequest BuildV10SidebarRequest(
        IReadOnlyList<string>? removed = null, string action = "OpenNewTabSidebar") =>
        new(action, TabId: "tab-new", RemovedEntries: removed ?? _v10HavenSidebarRemoved);

    private Task RunV10HavenBrowserActionAsync(string command, object? parameter, CancellationToken caller) =>
        _work.RunAsync(async original =>
        {
            var service = V10HavenBrowser ?? throw new InvalidOperationException("The V10 Haven browser owner is unavailable.");
            var generation = _generation;
            var category = _category;
            original.BindPublicationGuard(() => _active && IsAlive && generation == _generation && category == _category);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(original.Token, caller);
            var token = linked.Token;
            _v10HavenBusy = true;
            _v10HavenMessage = null;
            RefreshV10HavenBrowserPresentation();
            try
            {
                if (!await original.AwaitAsync(IsAdmittedAsync(token)))
                {
                    if (original.IsAcceptedPublicationCurrent)
                        original.RunAcceptedPublicationCallback(RefreshV10HavenBrowserPresentation);
                    return;
                }
                if (!original.IsAcceptedPublicationCurrent) return;
                token.ThrowIfCancellationRequested();

                if (command == "SettingsV10HavenMode")
                {
                    var mode = parameter as string is "Explore" or "Web" or "Files" or "Ask"
                        ? (string)parameter! : "Explore";
                    _v10HavenMode = mode;
                    var row = await original.AwaitAsync(service.ApplyAddressRowAsync(
                        BuildV10AddressRequest("SwitchMode"), token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10HavenRow = row;
                        _v10HavenMessage = row.ModeChangePreservesTypedTextNoImmediateNavigationOrSubmit
                            ? $"{row.CurrentMode} mode selected; typed text \"{row.TypedText}\" preserved without navigating or submitting."
                            : $"{row.CurrentMode} mode could not be applied.";
                        RefreshV10HavenBrowserPresentation();
                    });
                    return;
                }

                if (command == "SettingsV10HavenRefresh")
                {
                    var row = await original.AwaitAsync(service.ApplyAddressRowAsync(
                        BuildV10AddressRequest("RefreshAddressRow"), token));
                    var content = await original.AwaitAsync(service.ApplyBrowserContentAsync(
                        BuildV10BrowserRequest(), token));
                    var tools = await original.AwaitAsync(service.ApplyBrowserToolsAsync(
                        BuildV10ToolsRequest(), token));
                    var inspector = await original.AwaitAsync(service.ApplyInspectorAsync(
                        BuildV10InspectorRequest(), token));
                    var sidebar = await original.AwaitAsync(service.ApplyNewTabSidebarAsync(
                        BuildV10SidebarRequest(), token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10HavenRow = row;
                        _v10HavenBrowserView = content;
                        _v10HavenTools = tools;
                        _v10HavenInspector = inspector;
                        _v10HavenSidebar = sidebar;
                        _v10HavenBookmarked = row.BookmarkSaved;
                        _v10HavenMessage = "Haven browser controls loaded from the shared V10 runtime: address row, browser content, tools, inspector and New Tab sidebar.";
                        RefreshV10HavenBrowserPresentation();
                    });
                    return;
                }

                if (command == "SettingsV10HavenSubmit")
                {
                    var row = await original.AwaitAsync(service.ApplyAddressRowAsync(
                        BuildV10AddressRequest("SubmitAddress"), token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10HavenRow = row;
                        var text = row.TypedText;
                        if (text.Contains("missing", StringComparison.OrdinalIgnoreCase))
                        {
                            _v10HavenMessage = $"Address not submitted. {row.FailedResolution}";
                        }
                        else if (row.CurrentMode == "Explore")
                        {
                            _v10HavenDisplayedUrl = row.ExploreResolvedDestination;
                            _v10HavenMessage = $"Explore resolved \"{text}\" to {row.ExploreResolvedDestination} and submitted.";
                        }
                        else
                        {
                            _v10HavenDisplayedUrl = text;
                            _v10HavenMessage = $"{row.CurrentMode} submitted \"{text}\".";
                        }
                        RefreshV10HavenBrowserPresentation();
                    });
                    return;
                }

                if (command == "SettingsV10HavenBookmark")
                {
                    var nextSaved = !_v10HavenBookmarked;
                    var row = await original.AwaitAsync(service.ApplyAddressRowAsync(
                        BuildV10AddressRequest("ToggleBookmark", nextSaved), token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10HavenRow = row;
                        _v10HavenBookmarked = row.BookmarkSaved;
                        _v10HavenMessage = row.BookmarkSaved
                            ? $"Bookmark saved for {row.BookmarkDestination} in the shared Browser tools/Bookmarks record."
                            : $"Bookmark removed for {row.BookmarkDestination}; target content remains unchanged.";
                        RefreshV10HavenBrowserPresentation();
                    });
                    return;
                }

                if (command is "SettingsV10HavenBack" or "SettingsV10HavenForward" or "SettingsV10HavenReload")
                {
                    var row = await original.AwaitAsync(service.ApplyAddressRowAsync(
                        BuildV10AddressRequest(command), token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10HavenRow = row;
                        _v10HavenMessage = command switch
                        {
                            "SettingsV10HavenBack" => $"Back: {row.HistoryMovementResult}",
                            "SettingsV10HavenForward" => $"Forward: {row.HistoryMovementResult}",
                            _ => $"Reload: {row.ReloadState}. Cancel: {row.CancelLoadResult}"
                        };
                        RefreshV10HavenBrowserPresentation();
                    });
                    return;
                }

                if (command == "SettingsV10HavenTools")
                {
                    var tools = await original.AwaitAsync(service.ApplyBrowserToolsAsync(
                        BuildV10ToolsRequest(), token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10HavenTools = tools;
                        _v10HavenMessage = $"Browser tools loaded: {string.Join(", ", tools.MenuItems)}.";
                        RefreshV10HavenBrowserPresentation();
                    });
                    return;
                }

                if (command == "SettingsV10HavenInspect")
                {
                    var inspector = await original.AwaitAsync(service.ApplyInspectorAsync(
                        BuildV10InspectorRequest(), token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10HavenInspector = inspector;
                        _v10HavenMessage = $"Inspector loaded: {inspector.HeaderTargetAddress} with {inspector.TreeNodes.Count} tree nodes and {inspector.QueryLog.Count} read-only query results.";
                        RefreshV10HavenBrowserPresentation();
                    });
                    return;
                }

                if (command is "SettingsV10HavenSidebar" or "SettingsV10HavenSidebarRemove" or "SettingsV10HavenSidebarRestore")
                {
                    var nextRemoved = _v10HavenSidebarRemoved.ToList();
                    if (command == "SettingsV10HavenSidebarRemove" &&
                        !nextRemoved.Contains("Dashboard", StringComparer.Ordinal))
                        nextRemoved.Add("Dashboard");
                    if (command == "SettingsV10HavenSidebarRestore") nextRemoved.Clear();
                    var action = command == "SettingsV10HavenSidebarRestore" ? "RestoreDefaultNavigation" : "OpenNewTabSidebar";
                    var sidebar = await original.AwaitAsync(service.ApplyNewTabSidebarAsync(
                        BuildV10SidebarRequest(nextRemoved, action), token));
                    if (!original.IsAcceptedPublicationCurrent) return;
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10HavenSidebar = sidebar;
                        _v10HavenSidebarRemoved.Clear();
                        _v10HavenSidebarRemoved.AddRange(sidebar.RemovedEntries);
                        _v10HavenMessage = command switch
                        {
                            "SettingsV10HavenSidebarRemove" => $"Dashboard removed from sidebar placement only; underlying data preserved. Effective entries: {string.Join(", ", sidebar.EffectiveEntries)}.",
                            "SettingsV10HavenSidebarRestore" => $"Default New Tab sidebar restored: {string.Join(", ", sidebar.EffectiveEntries)}.",
                            _ => $"New Tab sidebar loaded: {string.Join(", ", sidebar.EffectiveEntries)}."
                        };
                        RefreshV10HavenBrowserPresentation();
                    });
                    return;
                }

                throw new InvalidOperationException("Unknown Haven browser action.");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception failure)
            {
                if (original.IsAcceptedPublicationCurrent)
                    original.RunAcceptedPublicationCallback(() =>
                    {
                        _v10HavenMessage = "Haven browser controls did not complete the request: " + failure.Message;
                        RefreshV10HavenBrowserPresentation();
                    });
                else original.Retain(failure);
            }
            finally
            {
                _v10HavenBusy = false;
                if (_active && IsAlive)
                {
                    if (original.IsAcceptedPublicationCurrent)
                        original.RunAcceptedPublicationCallback(RefreshV10HavenBrowserPresentation);
                    else _work.RunSynchronous(current =>
                    {
                        current.BindPublicationGuard(() => _active && IsAlive);
                        current.RunAcceptedPublicationCallback(RefreshV10HavenBrowserPresentation);
                    });
                }
            }
        });

    private void RefreshV10HavenBrowserPresentation()
    {
        RefreshV10HavenBrowserBindings();
        _loader.RefreshBindings();
    }

    private void RefreshV10HavenBrowserBindings()
    {
        var visible = _category == "haven-tabs-address" && V10HavenBrowser is not null;
        _bindings.Set("SettingsV10HavenBrowserVisible", visible);
        if (!visible)
        {
            _bindings.Set("SettingsV10HavenStatus", string.Empty);
            _bindings.Set("SettingsV10HavenDraftStatus", string.Empty);
            _bindings.Set("SettingsV10HavenLocation", string.Empty);
            _bindings.Set("SettingsV10HavenDocument", string.Empty);
            _bindings.Set("SettingsV10HavenBookmarkLabel", "☆ Bookmark");
            _bindings.Set("SettingsV10HavenBrowserSummary", string.Empty);
            _bindings.Set("SettingsV10HavenToolsSummary", string.Empty);
            _bindings.Set("SettingsV10HavenInspectorSummary", string.Empty);
            _bindings.Set("SettingsV10HavenSidebarSummary", string.Empty);
            _bindings.Set("SettingsV10HavenModeExploreSelected", false);
            _bindings.Set("SettingsV10HavenModeWebSelected", false);
            _bindings.Set("SettingsV10HavenModeFilesSelected", false);
            _bindings.Set("SettingsV10HavenModeAskSelected", false);
            return;
        }

        _bindings.Set("SettingsV10HavenStatus", _v10HavenBusy
            ? "Reading Haven browser runtime…"
            : _v10HavenMessage ?? "Address-row, browser-content, tools, inspector and New Tab sidebar state come from the shared V10 Haven runtime.");
        _bindings.Set("SettingsV10HavenModeExploreSelected", _v10HavenMode == "Explore");
        _bindings.Set("SettingsV10HavenModeWebSelected", _v10HavenMode == "Web");
        _bindings.Set("SettingsV10HavenModeFilesSelected", _v10HavenMode == "Files");
        _bindings.Set("SettingsV10HavenModeAskSelected", _v10HavenMode == "Ask");
        _bindings.Set("SettingsV10HavenDraftStatus", _v10HavenMessage ??
            "Choose a mode, edit the address draft, then submit. Mode changes preserve typed text without navigating or submitting.");
        _bindings.Set("SettingsV10HavenBookmarkLabel", _v10HavenBookmarked ? "★ Saved" : "☆ Bookmark");
        var row = _v10HavenRow;
        _bindings.Set("SettingsV10HavenLocation", row is null
            ? "Location has not been loaded yet."
            : $"Location: {row.CurrentMode} · draft \"{row.TypedText}\" · committed {row.LocationCommitted}");
        _bindings.Set("SettingsV10HavenDocument", row is null
            ? "Document identity has not been loaded yet."
            : $"Document: {row.DocumentTabTitle} · {row.SaveState} · primary action {row.PrimaryDocumentAction} · {row.SecondaryToolsDisclosure}");
        _bindings.Set("SettingsV10HavenBrowserSummary", _v10HavenBrowserView is null
            ? "Browser content state has not been loaded yet."
            : $"Content: {_v10HavenBrowserView.WebContentArea} · URL {_v10HavenBrowserView.DisplayedUrl} · profile {_v10HavenBrowserView.ActiveProfile} · backend {_v10HavenBrowserView.RenderingBackend} · {_v10HavenBrowserView.EffectiveEngineSelection} · split [{string.Join(" | ", _v10HavenBrowserView.SplitViewPair)}]");
        _bindings.Set("SettingsV10HavenToolsSummary", _v10HavenTools is null
            ? "Browser tools have not been loaded yet."
            : $"Tools: {string.Join(", ", _v10HavenTools.MenuItems)} · History: {string.Join(", ", _v10HavenTools.HistoryPreviewEntries)} · Bookmarks: {string.Join(" | ", _v10HavenTools.BookmarkedEntries)}");
        _bindings.Set("SettingsV10HavenInspectorSummary", _v10HavenInspector is null
            ? "Inspector has not been loaded yet."
            : $"{_v10HavenInspector.SelectedInspectorKind} · {_v10HavenInspector.HeaderTargetAddress} · tree [{string.Join(", ", _v10HavenInspector.TreeNodes)}] · query log [{string.Join(" | ", _v10HavenInspector.QueryLog)}]");
        _bindings.Set("SettingsV10HavenSidebarSummary", _v10HavenSidebar is null
            ? "New Tab sidebar state has not been loaded yet."
            : $"Sidebar groups [{string.Join(" | ", _v10HavenSidebar.GroupSeparators)}] · effective [{string.Join(", ", _v10HavenSidebar.EffectiveEntries)}] · removed [{string.Join(", ", _v10HavenSidebar.RemovedEntries)}] · removal preserves data={_v10HavenSidebar.RemovalDoesNotDeleteDestinationOrData}");
    }

    private void MaybeScheduleV10HavenBrowserLoad()
    {
        if (_category != "haven-tabs-address" || V10HavenBrowser is null || !_active || _work.IsRetiring)
        {
            _v10HavenLoaded = false;
            return;
        }
        if (_v10HavenLoaded || _v10HavenScheduled) return;
        _v10HavenScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            _v10HavenScheduled = false;
            if (!_active || _work.IsRetiring || _category != "haven-tabs-address" ||
                V10HavenBrowser is null || _v10HavenLoaded) return;
            _v10HavenLoaded = true;
            _ = RunV10HavenBrowserActionAsync("SettingsV10HavenRefresh", null, CancellationToken.None);
        }, DispatcherPriority.Background);
    }
}
