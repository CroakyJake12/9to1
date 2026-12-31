#if !ANDROID
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Application.Haven;
using Haven.Browser;
using Haven.Core;
using Haven.Desktop.Overlay;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using Haven.Desktop.Views.Pages.Present;
using Haven.Desktop.Views.Pages.Write;
using HavenOS.Apps.Browse;
using HavenOS.Apps.Canvas;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop;

public sealed partial class App
{
    internal sealed partial class UnifiedWorkspaceHost
    {
        private WorkChatWidget? _workWidget;
        private async Task RetireWorkWidgetAsync()
        {
            var widget = _workWidget;
            _workWidget = null;
            if (widget is not null) await widget.CloseAsync();
        }

        // One real Spaces Chat page, borrowed by the active Work tab. Never mirror
        // the transcript or maintain an independent context, draft or history store.
        private sealed class WorkChatWidget : ContentControl, ICuiWritableBindingContext,
            ICuiActionDispatcher, ICuiActionAvailability, INotifyPropertyChanged
        {
            private readonly UnifiedWorkspaceHost _owner;
            private readonly ContentControl _slot = new();
            private readonly CuiControlLoader _loader;
            private readonly CuiContainerControl _chatBar;
            private double _lastBarCap = double.NaN;
            private Size? _lastSceneHostExtent;
            private readonly CancellationTokenSource _lifetime = new();
            private readonly List<Task> _retirements = [];
            private NewChatPage? _chat;
            private Guid? _tab;
            private AppContentAddress? _address;
            private WritePage? _writer;
            private PresentPage? _present;
            private CanvasHostSurface? _canvas;
            private bool _expanded, _more, _closed, _busy;
            private string _notice = "";
            private Task? _pending;
            public new event PropertyChangedEventHandler? PropertyChanged;

            internal WorkChatWidget(UnifiedWorkspaceHost owner)
            {
                _owner = owner;
                IsVisible = false;
                VerticalAlignment = VerticalAlignment.Bottom;
                HorizontalAlignment = HorizontalAlignment.Center;
                HorizontalContentAlignment = HorizontalAlignment.Stretch;
                VerticalContentAlignment = VerticalAlignment.Bottom;
                var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
                NineToOne.Web.BrowserCanonicalIcons.Register(registry, HavenUI.Backend.HavenPackagedSvgResolver.Resolve);
                registry.RegisterObjectRenderer("work.chatpage", _ => _slot);
                _loader = new CuiControlLoader(registry);
                _loader.SetSurface("Work");
                _loader.SetThemePreferenceContext(owner._homeTheme!.Context);
                _loader.SetBindingContext(this);
                _loader.SetActionDispatcher(this);
                using var stream = typeof(App).Assembly.GetManifestResourceStream("Haven.Desktop.Work.WorkChat.cui")
                    ?? throw new InvalidDataException("Work chat markup is missing.");
                using var reader = new StreamReader(stream);
                var document = new CuiRichParser().Parse(reader.ReadToEnd(), "WorkChat.cui");
                var loaded = _loader.TryLoad(document);
                if (loaded.Root == null || loaded.Diagnostics.Any(d => d.Severity == CuiDiagnosticSeverity.Error))
                {
                    var diagnostics = string.Join(" ", loaded.Diagnostics.Where(d => d.Severity == CuiDiagnosticSeverity.Error)
                        .Select(d => $"{d.Code} {d.Message}"));
                    _loader.Dispose();
                    throw new InvalidDataException("Work chat could not be opened. " + diagnostics);
                }
                if (FindNamedContainer(loaded.Root, "work-chat-bar") is not { } chatBar)
                {
                    _loader.Dispose();
                    throw new InvalidDataException("Work chat viewport is missing.");
                }
                _chatBar = chatBar;
                _loader.WireBindings(loaded.Root);
                Content = loaded.Root;
                _owner.SizeChanged += Resize;
                LayoutUpdated += WorkLayoutUpdated;
            }

            private void Resize(object? sender, SizeChangedEventArgs e) => Refresh();
            private bool Current() => !_closed && _owner.IsCurrent && _owner._chrome?.State.SelectedTab is { } tab &&
                tab.Id == _tab && tab.Address == _address && tab.ProfileId == _owner._actor?.ProfileId &&
                tab.Privacy == BrowserTabPrivacy.Standard &&
                _owner._chrome.ObserveOriginalAppContent(tab.Id) is { IsPublicationCurrent: true };

            internal void Observe()
            {
                if (_closed || !_owner.IsCurrent || _owner._chrome is not { } chrome) return;
                var tab = chrome.State.SelectedTab;
                var eligible = tab.Privacy == BrowserTabPrivacy.Standard && tab.ProfileId == _owner._actor?.ProfileId &&
                    tab.Address.Namespace == AppContentNamespace.NativeApp &&
                    tab.Address.Authority is "write" or "boards" or "canvas" or "present" or "data" or "forms" or "decks";
                if (_tab != tab.Id || _address != tab.Address || !eligible)
                {
                    if (_writer != null) { _writer.SetSpacesChatMounted(false); _writer = null; }
                    ClearPresentMount();
                    _canvas = null;
                    RetirePage();
                    _expanded = _more = false;
                    _notice = "";
                    _tab = eligible ? tab.Id : null;
                    _address = eligible ? tab.Address : null;
                }
                if (!eligible || !Current()) { ClearPresentMount(); _canvas = null; IsVisible = false; return; }
                var present = tab.Address.Authority == "present" &&
                    chrome.ObserveOriginalAppContent(tab.Id) is IBrowseNativeAppContentSession { IsPublicationCurrent: true } presentOwner
                        ? presentOwner.OriginalNativeView as PresentPage : null;
                if (!ReferenceEquals(_present, present)) { ClearPresentMount(); _present = present; }
                _canvas = tab.Address.Authority == "canvas" &&
                    chrome.ObserveOriginalAppContent(tab.Id) is IBrowseNativeAppContentSession canvasOwner
                    ? canvasOwner.OriginalNativeView as CanvasHostSurface : null;
                if (tab.Address.Authority == "write" &&
                    chrome.ObserveOriginalAppContent(tab.Id) is IBrowseNativeAppContentSession native &&
                    native.OriginalNativeView is WritePage writer)
                {
                    _writer = writer;
                    writer.SetSpacesChatMounted(true);
                    if (writer.Document == null) { IsVisible = false; return; }
                }
                IsVisible = true;
                Refresh();
                ObservePresentMount();
            }

            private void Refresh()
            {
                if (_closed) return;
                var left = _writer != null && _owner.Bounds.Width > 1020 ? 220 : 0;
                ApplyPlacement(left);
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
            }

            private void WorkLayoutUpdated(object? sender, EventArgs e)
            {
                ObservePresentMount();
                _chat?.ObserveWorkOptionsPlacement();
                // Docking a shared inspector can change the actual scene host
                // without a window resize; Canvas can additionally move its
                // real tool strip. Reflow only for these owners, never from a
                // child composer measurement or by republishing bindings.
                if (_closed || !IsEffectivelyVisible || !Current()) return;
                var hostExtentChanged = FindWorkSceneHost()?.Bounds.Size != _lastSceneHostExtent;
                var currentCanvas = _canvas is { } canvas && _owner._chrome is { } chrome &&
                    _tab is { } tabId && chrome.TryObserveOriginalAppContent(tabId, out var session) &&
                    session is IBrowseNativeAppContentSession { IsPublicationCurrent: true } native &&
                    ReferenceEquals(native.OriginalNativeView, canvas);
                if (hostExtentChanged || currentCanvas) ApplyPlacement(Margin.Left);
            }

            private void ClearPresentMount()
            {
                var present = _present;
                _present = null; // Layout updates must not mark the departing page again.
                present?.SetSpacesChatMounted(false);
            }

            private void ObservePresentMount()
            {
                if (_present is not { } present) return;
                var root = TopLevel.GetTopLevel(this);
                // The shared widget must be really mounted alongside this
                // precise published native page, not inferred from an app key.
                if (_closed || !IsEffectivelyVisible || root is null || !present.IsEffectivelyVisible ||
                    !ReferenceEquals(root, TopLevel.GetTopLevel(present)) || !Current() ||
                    _owner._chrome is not { } chrome || _tab is not { } tabId ||
                    !chrome.TryObserveOriginalAppContent(tabId, out var session) ||
                    session is not IBrowseNativeAppContentSession { IsPublicationCurrent: true } native ||
                    !ReferenceEquals(native.OriginalNativeView, present))
                {
                    present.SetSpacesChatMounted(false);
                    return;
                }

                double? inset = null;
                // Read the actual collapsed CUI opener in the Present page's
                // coordinate space, after layout. Expanded Chat remains a
                // floating overlay and retains the last collapsed clearance.
                if (!_expanded && this.GetVisualDescendants().OfType<Button>().FirstOrDefault(control =>
                        control.Name == "work-chat-open" && control.IsEffectivelyVisible) is { } opener &&
                    opener.Bounds.Height > 0 && opener.TranslatePoint(new Point(0, 0), present) is { } point &&
                    point.Y >= 0 && point.Y + opener.Bounds.Height <= present.Bounds.Height + 1)
                    inset = Math.Ceiling(present.Bounds.Height - point.Y + 8);
                present.SetSpacesChatMounted(true, inset);
            }

            // Work's composer is a small floating page, not the available
            // workspace for its existing options portal. Project only the
            // original, still-published native app's visible workspace. Never
            // infer an app rectangle from a key, tab title or previous owner.
            private Rect? ReadWorkOptionsWorkspace(NewChatPage page, IBrowseNativeAppContentSession original,
                Control appView, Control opener)
            {
                if (!_expanded || !IsEffectivelyVisible || !Current() || !ReferenceEquals(_chat, page) ||
                    !ReferenceEquals(_slot.Content, page) || !page.IsEffectivelyVisible ||
                    !appView.IsEffectivelyVisible || !opener.IsEffectivelyVisible ||
                    !opener.GetVisualAncestors().Contains(page) ||
                    _owner._chrome is not { } chrome || _tab is not { } tabId ||
                    chrome.ObserveOriginalAppContent(tabId) is not IBrowseNativeAppContentSession { IsPublicationCurrent: true } current ||
                    !ReferenceEquals(current, original) || !ReferenceEquals(current.OriginalNativeView, appView) ||
                    TopLevel.GetTopLevel(this) is not { } root ||
                    !ReferenceEquals(TopLevel.GetTopLevel(page), root) ||
                    !ReferenceEquals(TopLevel.GetTopLevel(appView), root) ||
                    !ReferenceEquals(TopLevel.GetTopLevel(opener), root) ||
                    FindWorkSceneHost() is not { } sceneHost ||
                    !appView.GetVisualAncestors().Contains(sceneHost) ||
                    sceneHost.TranslatePoint(default, root) is not { } hostPoint ||
                    appView.TranslatePoint(default, root) is not { } appPoint ||
                    opener.TranslatePoint(default, root) is not { } openerPoint)
                    return null;

                var workspace = new Rect(appPoint, appView.Bounds.Size)
                    .Intersect(new Rect(hostPoint, sceneHost.Bounds.Size))
                    .Intersect(new Rect(root.ClientSize));
                var anchor = new Rect(openerPoint, opener.Bounds.Size);
                // If a genuinely oversized Work body scrolls its original
                // opener out of view, a stale offscreen options anchor must
                // not hold an apparently actionable popup over another area.
                foreach (var viewport in opener.GetVisualAncestors().OfType<ScrollContentPresenter>())
                {
                    if (viewport.TranslatePoint(default, root) is not { } viewportPoint ||
                        !new Rect(viewportPoint, viewport.Bounds.Size).Contains(anchor)) return null;
                }
                return workspace.Width > 0 && workspace.Height > 0 &&
                    anchor.Width > 0 && anchor.Height > 0 && workspace.Contains(anchor) ? workspace : null;
            }

            private CuiContainerControl? FindWorkSceneHost() =>
                this.GetVisualAncestors().OfType<CuiContainerControl>().FirstOrDefault(control =>
                    control.Name == SharedSceneHostId && control.IsEffectivelyVisible);

            private void ApplyPlacement(double left)
            {
                var sceneHost = FindWorkSceneHost();
                _lastSceneHostExtent = sceneHost?.Bounds.Size;
                var width = _expanded ? Math.Clamp(_owner.Bounds.Width - left - 44, 210, 750) : 138;
                if (sceneHost is { Bounds.Width: > 0 })
                    width = Math.Min(width, Math.Max(1, sceneHost.Bounds.Width - left - (_expanded ? 44 : 0)));
                if (Width != width) Width = width;
                var bottom = _address?.Authority == "canvas" ? 84d : _writer == null ? 22d : 49d;
                var maxHeight = Math.Max(108, _owner.Bounds.Height - 192);
                if (_canvas is { } canvas)
                {
                    // Observe the actual complete visible tool strip (primary +
                    // secondary), in the shared overlay's own coordinate space.
                    // The authored Canvas workspace reserves a 152px bottom row;
                    // use that plus shared 8px spacing before geometry settles.
                    const double fallback = 160, gap = 8;
                    if (this.GetVisualParent() is Control host && host.Bounds.Height > 0)
                    {
                        var (editorActive, top) = canvas.ObserveWorkChatToolbar(host);
                        if (editorActive)
                        {
                            bottom = top is { } y && y >= 0 && y <= host.Bounds.Height
                                ? Math.Max(84, Math.Ceiling(host.Bounds.Height - y + gap))
                                : fallback;
                            maxHeight = Math.Min(maxHeight, Math.Max(108, host.Bounds.Height - bottom - 112));
                        }
                    }
                    else bottom = fallback;
                }
                // The actual authored host may be smaller than the overall
                // window (e.g. shared inspector). Keep the existing app
                // placement/headroom policy, but never grant a larger viewport
                // than the mounted host has after its bottom reserve.
                if (sceneHost is { Bounds.Height: > 0 })
                    maxHeight = Math.Min(maxHeight, Math.Max(1, sceneHost.Bounds.Height - bottom));
                var margin = new Thickness(left, 0, 0, bottom);
                // Stable native-DIP cap on the actual CUI grid. Its Auto rows
                // account for real variable chrome; only the body can scroll.
                if (Margin != margin) Margin = margin;
                if (MaxHeight != maxHeight) MaxHeight = maxHeight;
                if (_lastBarCap != maxHeight)
                {
                    _lastBarCap = maxHeight;
                    CuiPropertyPresentation.Set(_chatBar, "MaxHeight", maxHeight, CuiPropertyLevel.Overlay, "Work chat viewport");
                }
                // No child SizeChanged feedback. The page consumes one finite
                // probe budget during normal native measure.
                _chat?.SetWorkMeasureBudget(Width, maxHeight, Math.Clamp(_owner.Bounds.Height * .4, 180, 390), 180);
            }

            public bool TryGetValue(string key, out object? value)
            {
                value = key switch
                {
                    "Open" => _expanded,
                    "Closed" => !_expanded,
                    "Suggestion" => _suggestion,
                    "Tools" => _more && _chat != null,
                    "Ready" => _chat != null,
                    "Notice" => _notice,
                    "HasNotice" => _notice.Length != 0,
                    "Saved" => _chat?.HasSavedConversationRoute == true,
                    "CanReview" => _writer != null,
                    "CanReference" => _chat is { WorkContextDetached: true },
                    _ => null
                };
                return value != null;
            }

            public bool TrySetValue(string path, object? value) => false;
            public bool? IsActionAvailable(string command) => !_closed && !_busy &&
                (command != "spaces" || _chat is { IsSending: false, HasSavedConversationRoute: true });

            public ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
            {
                if (!Current() || IsActionAvailable(command) != true) return ValueTask.CompletedTask;
                _pending = RunAsync(command, token);
                return new(_pending);
            }

            private async Task RunAsync(string command, CancellationToken token)
            {
                var tab = _owner._chrome!.State.SelectedTab;
                var origin = new BrowseAppContentRequest(tab.Id, tab.Address, tab.ProfileId, tab.Privacy);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
                var ct = linked.Token;
                bool Same() => !ct.IsCancellationRequested && Current() && _tab == tab.Id && _address == tab.Address;
                _busy = true;
                _notice = "";
                try
                {
                    if (command == "hide")
                    {
                        _expanded = false;
                        _chat?.ObserveWorkOptionsPlacement();
                        return;
                    }
                    if (command == "more")
                    {
                        _more = !_more;
                        if (_more) Suggest();
                        return;
                    }
                    if (command == "review" && _writer != null)
                    {
                        _expanded = false;
                        _writer.OpenWritingTools();
                        return;
                    }
                    if (command == "model")
                    {
                        await _owner.OpenModelPickerPanelAsync(ct);
                        if (Same() && _chat != null) await _chat.RefreshModelsAsync();
                        return;
                    }
                    if (command == "open")
                    {
                        _expanded = true;
                        _notice = "Opening Spaces…";
                        Refresh();
                        if (_chat == null)
                        {
                            await _owner.AdmitHomeAsync(origin, ct);
                            var services = _owner._services;
                            var actor = _owner._actor!;
                            var setup = services.GetRequiredService<SpacesOriginalStoreSetupBackend>();
                            var storage = await setup.EnsureOriginalNewEmptyStoreAsync(ct);
                            if (!Same() || storage.Actor != actor || !storage.IsOwned) throw new UnauthorizedAccessException();
                            var space = await services.GetRequiredService<SpaceRegistry>().GetAsync(SpaceRegistry.ChatSpaceId, ct);
                            if (!Same() || space is not { IsBuiltIn: true, IsArchived: false, Kind: SpaceKind.Chat })
                                throw new UnauthorizedAccessException();
                            var factory = new OverlayChatSessionFactory(services,
                                services.GetRequiredService<IConversationRepository>(),
                                services.GetRequiredService<CapabilityRegistryService>(),
                                services.GetRequiredService<ICatalogRepository>(),
                                services.GetRequiredService<IModeRegistry>(), _owner._homeTheme!.Context);
                            var page = await factory.CreateNewScopedChatAsync(space.Id, ct);
                            try
                            {
                                await _owner.AdmitHomeAsync(origin, ct);
                                if (!Same()) return;
                                page.StorageOwner = setup;
                                page.StorageReviewActor = actor;
                                page.CanReviewStorage = () => Current() && _chat == page;
                                page.ProfileContexts = new DesktopCloudModels(services, actor.ProfileId);
                                page.BindContentWidth(services.GetService<ConversationLayoutService>()?.For(actor));
                                if (services.GetService<ConversationLayoutService>() is { } presentation)
                                {
                                    page.BindDiagnostics(presentation.DiagnosticsFor(actor));
                                    page.BindAppSuggestions(app => presentation.CanSuggest(actor, app));
                                }
                                if (services.GetService<HomeModelOutcomes>() is { } outcomes)
                                    page.BindOutcomes(outcomes, actor, tab.Id);
                                page.UseHostModelPicker();
                                page.ConfigureWorkComposer(_writer != null ? "Write a paragraph about…" : "Ask about your work…");
                                page.ConversationStateChanged += ChatChanged;
                                page.ChangeModelRequested += ChangeModel;
                                page.ManageLocalModelsRequested += ChangeModel;
                                if (CanUseContext(tab))
                                {
                                    page.WorkContext = async cancellation =>
                                    {
                                        if (!Current() || _chat != page) throw new UnauthorizedAccessException();
                                        return await new SharedHostContext(_owner).CaptureWorkReferenceAsync(tab, cancellation);
                                    };
                                    var initial = await new SharedHostContext(_owner).CaptureWorkReferenceAsync(tab, ct);
                                    if (!Same()) return;
                                    page.AttachWorkReference(initial);
                                }
                                _slot.Content = page;
                                _chat = page;
                                if (_owner._chrome?.ObserveOriginalAppContent(tab.Id) is
                                    IBrowseNativeAppContentSession { IsPublicationCurrent: true } native)
                                {
                                    var appView = native.OriginalNativeView;
                                    page.BindWorkOptionsWorkspace(opener => ReadWorkOptionsWorkspace(page, native, appView, opener));
                                }
                            }
                            finally { if (_chat != page) await page.DisposeAsync(); }
                        }
                        _notice = "";
                        Refresh();
                        _chat.FocusComposer();
                        return;
                    }
                    if (_chat is not { } chat) return;
                    if (command == "spaces" && chat.HasSavedConversationRoute && !chat.IsSending)
                    {
                        await chat.PrepareWorkspaceNavigationAsync();
                        await _owner.AdmitHomeAsync(origin, ct);
                        if (!Same() || _chat != chat || !chat.HasSavedConversationRoute || chat.IsTemporary) return;
                        var address = AppContentAddress.Parse($"9to1://spaces/selected/{SpaceRegistry.ChatSpaceId:D}/chat/{chat.ConversationId:D}");
                        _expanded = false;
                        await RetirePage();
                        if (Same()) await _owner._chrome.OpenContentAsync(address, true, tab.Id, ct);
                        return;
                    }
                    if (command == "attach" && chat.WorkContext != null)
                    {
                        var reference = await chat.WorkContext(ct);
                        if (Same() && chat == _chat) chat.AttachWorkReference(reference);
                        return;
                    }
                    if (command != "suggest") return;
                    if (chat.HasWorkDraft) { _notice = "Finish or clear your draft first."; return; }
                    Suggest();
                    chat.SetDraft(_instruction);
                    _more = false;
                }
                catch (OperationCanceledException) when (!Same()) { }
                catch (UnauthorizedAccessException)
                {
                    if (Same()) _notice = "Check your profile and open Spaces to review access. No document was sent.";
                }
                catch (Exception error)
                {
                    System.Diagnostics.Trace.TraceWarning("Work chat command failed ({0}).", error.GetType().Name);
                    if (Same()) _notice = "Couldn’t complete that action. Open Chat in Spaces to check your conversation.";
                }
                finally { _busy = false; Refresh(); }
            }

            private string _suggestion = "Suggest a next step", _instruction = "";
            private bool CanUseContext(BrowseTabSnapshot tab)
            {
                if (tab.Address.Authority == "canvas") return _owner._chrome?.ObserveOriginalAppContent(tab.Id)
                    is IBrowseNativeAppContentSession { OriginalNativeView: HavenOS.Apps.Canvas.CanvasHostSurface canvas }
                    && canvas.ObserveSavedContext() != null;
                return _owner.CaptureWorkDocument(tab) is { HasLiveContent: true };
            }

            // Derive suggestions locally. No background model request and no
            // document text is copied into the draft, history or UI logs.
            private void Suggest()
            {
                var doc = _chat?.WorkContextDetached == false ? _owner.CaptureActiveWorkDocument() : null;
                var selection = doc?.SelectionExcerpt?.Trim();
                var text = !string.IsNullOrWhiteSpace(selection) ? selection : doc?.DocumentContent?.Trim() ?? "";
                (_suggestion, _instruction) = text switch
                {
                    "" => ("Plan a first draft", "Help me outline a first draft. Ask what I want to achieve."),
                    _ when doc?.App == "data" => ("Explain the selected data", "Describe the pattern in these selected cells and flag gaps. Do not edit the workbook."),
                    _ when text.Contains('=') && text.Any(char.IsDigit) => ("Check the working", "Find the first step that needs attention and give one hint without revealing the answer."),
                    _ when text.EndsWith('?') => ("Explore this question", "Explain how to approach this question and give one example."),
                    _ when doc?.SelectionKind == "slide" => ("Draft speaker notes", "Draft short speaker notes using only the visible slide text."),
                    _ when !string.IsNullOrWhiteSpace(selection) => ("Clarify the selection", "Suggest a clearer version of the selected passage, preserving its meaning and tone."),
                    _ when text.Length > 700 => ("Summarise the document", "Summarise the main claims in the document excerpt and flag anything unclear."),
                    _ => ("Suggest a next step", "Read this draft and suggest one useful next step.")
                };
            }

            internal void ApplyRoute(HavenModelProjectionSnapshot? snapshot, AuthenticatedResourceActor actor)
            {
                if (_chat is { } page && Current())
                    page.ApplyCommittedHomeModelRoute(snapshot, actor, page.ModelSelectionRevision);
            }

            private void ChangeModel(object? sender, EventArgs args) => _ = DispatchAsync("model", null);
            private void ChatChanged(object? sender, EventArgs args)
            {
                if (ReferenceEquals(sender, _chat)) Refresh();
            }

            private Task RetirePage()
            {
                if (_chat is not { } page) return Task.CompletedTask;
                _chat = null;
                // Clear the captured Work route before the existing original
                // close/drain owns retirement of the composer and its popup.
                page.UnbindWorkOptionsWorkspace();
                page.UnbindWorkMeasureBudget();
                _slot.Content = null;
                page.WorkContext = null;
                page.ConversationStateChanged -= ChatChanged;
                page.ChangeModelRequested -= ChangeModel;
                page.ManageLocalModelsRequested -= ChangeModel;
                _retirements.RemoveAll(t => t.IsCompletedSuccessfully);
                var task = page.CloseAndDrainAsync();
                _retirements.Add(task);
                return task;
            }

            internal async Task CloseAsync()
            {
                _closed = true;
                _lifetime.Cancel();
                _owner.SizeChanged -= Resize;
                LayoutUpdated -= WorkLayoutUpdated;
                ClearPresentMount();
                _canvas = null;
                try
                {
                    if (_pending != null) await _pending;
                    _ = RetirePage();
                    await Task.WhenAll(_retirements);
                }
                finally { _loader.Dispose(); _lifetime.Dispose(); }
            }
        }
    }
}
#endif
