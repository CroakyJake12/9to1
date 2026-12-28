#if !ANDROID
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Browser;
using Haven.Core;
using Haven.Desktop.Overlay;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using Haven.Desktop.Views.Pages.Write;
using HavenOS.Apps.Browse;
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
            private readonly CancellationTokenSource _lifetime = new();
            private readonly List<Task> _retirements = [];
            private NewChatPage? _chat;
            private Guid? _tab;
            private AppContentAddress? _address;
            private WritePage? _writer;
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
                _loader.WireBindings(loaded.Root);
                Content = loaded.Root;
                _owner.SizeChanged += Resize;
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
                    RetirePage();
                    _expanded = _more = false;
                    _notice = "";
                    _tab = eligible ? tab.Id : null;
                    _address = eligible ? tab.Address : null;
                }
                if (!eligible || !Current()) { IsVisible = false; return; }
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
            }

            private void Refresh()
            {
                if (_closed) return;
                var left = _writer != null && _owner.Bounds.Width > 1020 ? 220 : 0;
                Width = _expanded ? Math.Clamp(_owner.Bounds.Width - left - 44, 210, 750) : 112;
                Margin = new Thickness(left, 0, 0, _writer == null ? 22 : 49);
                MaxHeight = Math.Max(108, _owner.Bounds.Height - 192);
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
            }

            private bool Started => _chat is { HasStarted: true } or { IsSending: true };
            public bool TryGetValue(string key, out object? value)
            {
                value = key switch
                {
                    "Open" => _expanded,
                    "Closed" => !_expanded,
                    "Suggestions" => _expanded && _chat != null && !Started,
                    "Tools" => _more || Started || _notice.Length != 0,
                    "Ready" => _chat != null,
                    "Notice" => _notice,
                    "HasNotice" => _notice.Length != 0,
                    "ChatHeight" => Started ? Math.Clamp(_owner.Bounds.Height * .4, 148, 390) : 110d,
                    "Saved" => _chat?.HasSavedConversationRoute == true,
                    "CanReview" => _writer != null,
                    "ReferenceLabel" => _address?.Authority switch
                    {
                        "write" => "Attach text", "present" => "Attach slide text", _ => "Attach saved summary"
                    },
                    "CanReference" => _address?.Authority is "write" or "present" or "canvas",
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
                    if (command == "hide") { _expanded = false; return; }
                    if (command == "more") { _more = !_more; return; }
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
                                if (services.GetService<HomeModelOutcomes>() is { } outcomes)
                                    page.BindOutcomes(outcomes, actor, tab.Id);
                                page.ConfigureWorkComposer(_writer != null ? "Write a paragraph about…" : "Ask about your work…");
                                page.ConversationStateChanged += ChatChanged;
                                page.ChangeModelRequested += ChangeModel;
                                page.ManageLocalModelsRequested += ChangeModel;
                                _slot.Content = page;
                                _chat = page;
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
                    if (command == "attach")
                    {
                        var reference = await new SharedHostContext(_owner).CaptureWorkReferenceAsync(tab, ct);
                        if (Same() && chat == _chat) chat.AttachWorkReference(reference);
                        return;
                    }
                    if (chat.HasWorkDraft) { _notice = "Finish or clear your draft before choosing a suggestion."; return; }
                    var prompt = command switch
                    {
                        "format" => "Match the document’s heading, list and paragraph formatting. Draft the following section: ",
                        "style" => "Match the voice and sentence structure of my writing. Draft a new paragraph about ",
                        "notes" => "Turn these notes into a meeting summary with decisions, owners and next steps. Flag any missing details.\n\n",
                        _ => ""
                    };
                    if (prompt.Length == 0) return;
                    if (command is "format" or "style" && _address?.Authority is "write" or "present")
                    {
                        var reference = await new SharedHostContext(_owner).CaptureWorkReferenceAsync(tab, ct);
                        if (!Same() || chat != _chat) return;
                        chat.AttachWorkReference(reference);
                    }
                    chat.SetDraft(prompt);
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

            private void ChangeModel(object? sender, EventArgs args) => _ = DispatchAsync("model", null);
            private void ChatChanged(object? sender, EventArgs args)
            {
                if (ReferenceEquals(sender, _chat)) Refresh();
            }

            private Task RetirePage()
            {
                if (_chat is not { } page) return Task.CompletedTask;
                _chat = null;
                _slot.Content = null;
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
