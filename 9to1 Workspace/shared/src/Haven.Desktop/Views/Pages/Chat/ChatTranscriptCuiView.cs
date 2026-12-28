using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Desktop.HavenUI.Backend;
using HavenOS.Apps.Spaces.UI;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>
/// Single reusable canonical CUI conversation transcript view backed by compiled
/// <c>UI/Chat/ChatTranscript.cui</c>. Mounted by both Ordinary Chat (<see cref="ChatHavenScene"/>)
/// and Team Chat (<see cref="ChatSpacePage"/>). Owns no backend store, send loop or permission grant.
/// </summary>
internal sealed class ChatTranscriptCuiView : ContentControl, IDisposable
{
    private readonly CuiSceneHost _host;
    private readonly ChatTranscriptBindings _bindings;
    private readonly CuiThemePreferenceContext? _theme;
    private readonly HavenDesktopImageResolver _avatarResolver = new();
    private readonly Func<Guid, Control?>? _generatedContentFactory;
    private readonly object _gate = new();
    private ScrollViewer? _scroll;
    private Task<CuiSceneAvailability>? _show;
    private Task? _close;
    private volatile bool _closing;

    internal ChatTranscriptCuiView(
        Func<ChatTranscriptActionRequest, ValueTask> dispatchAction,
        CuiThemePreferenceContext? theme = null,
        Func<Guid, Control?>? generatedContentFactory = null)
    {
        _bindings = new ChatTranscriptBindings(dispatchAction);
        _theme = theme;
        _generatedContentFactory = generatedContentFactory;
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        NineToOne.Web.BrowserCanonicalIcons.Register(registry, ResolveTranscriptImage);
        registry.RegisterObjectRenderer("ChatMarkdown", _ => CreateMarkdownView());
        registry.RegisterObjectRenderer("ChatGeneratedContent", _ => new GeneratedContentSlot(this));
        registry.BindAuthoredControl("chat-transcript-scroll", _ =>
        {
            var container = new CuiContainerControl("Vertical Stack");
            container.AttachedToVisualTree += (_, _) => AttachScrollViewer(container);
            return container;
        });
        _host = new CuiSceneHost(registry);
        Content = _host;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        AutomationProperties.SetAutomationId(this, "ChatTranscriptCuiView");
        AutomationProperties.SetName(this, "Conversation messages");
    }

    internal event EventHandler<ChatTranscriptCodeActionRequest>? CodeActionRequested;
    internal event EventHandler? ScrollPositionChanged;

    internal double InterfaceScale => CuiInterfaceScale.For(_host);

    internal bool IsFollowingLatest
    {
        get
        {
            if (_scroll is not { } scroll) return true;
            var max = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
            return ChatTranscriptScrollPolicy.ShouldFollow(max, scroll.Offset.Y);
        }
    }

    internal Task<CuiSceneAvailability> InitializeAsync(CancellationToken token = default)
    {
        lock (_gate)
        {
            if (_closing) throw new ObjectDisposedException(nameof(ChatTranscriptCuiView));
            return _show ??= _host.ShowAsync(new CuiNativeScene(
                "spaces.chat.transcript", "Conversation transcript", "Chat",
                SpacesCompiledCuiDocument.LoadStateless("UI/Chat/ChatTranscript.cui"),
                _bindings, _bindings, ChatSpacePage.ImmediateReadinessInstance)
            {
                ThemePreference = _theme,
                IsPublicationCurrent = () => !_closing
            }, token);
        }
    }

    internal void SetMessages(IReadOnlyList<ChatTranscriptMessage> messages)
    {
        if (_closing) return;
        _bindings.SetMessages(messages);
    }

    internal void SetContentMaxWidth(double maxWidth)
    {
        if (_closing) return;
        _bindings.SetContentMaxWidth(maxWidth);
    }

    internal void SetReadingInset(double height)
    {
        if (_closing) return;
        _bindings.SetReadingInset(height);
    }

    internal void SetCompactActions(bool compact)
    {
        if (_closing) return;
        _bindings.SetCompactActions(compact);
    }

    internal void ScrollToEnd()
    {
        if (_scroll is not { } scroll) return;
        var max = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
        scroll.Offset = new Vector(scroll.Offset.X, max);
        ScrollPositionChanged?.Invoke(this, EventArgs.Empty);
    }

    internal Task CloseAsync()
    {
        lock (_gate)
        {
            if (_close is not null) return _close;
            _closing = true;
            _bindings.Retire();
            if (_scroll is not null) _scroll.ScrollChanged -= OnScrollChanged;
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _close = CloseOriginalAsync(start.Task);
            start.SetResult();
            return _close;
        }
    }

    private async Task CloseOriginalAsync(Task start)
    {
        await start.ConfigureAwait(false);
        await _host.CloseOriginalAsync().ConfigureAwait(false);
    }

    public void Dispose()
    {
        _ = CloseAsync();
        if (Dispatcher.UIThread.CheckAccess()) Content = null;
    }

    private void AttachScrollViewer(CuiContainerControl container)
    {
        if (_closing) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_closing) return;
            var found = container.GetVisualDescendants().OfType<ScrollViewer>()
                .FirstOrDefault(item => ReferenceEquals(item.GetVisualAncestors().OfType<CuiContainerControl>().FirstOrDefault(), container));
            if (found is null || ReferenceEquals(_scroll, found)) return;
            if (_scroll is not null) _scroll.ScrollChanged -= OnScrollChanged;
            _scroll = found;
            _scroll.ScrollChanged += OnScrollChanged;
            ScrollPositionChanged?.Invoke(this, EventArgs.Empty);
        }, DispatcherPriority.Loaded);
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e) =>
        ScrollPositionChanged?.Invoke(this, EventArgs.Empty);

    private Avalonia.Media.IImage? ResolveTranscriptImage(string source, Control target) =>
        source.StartsWith("avatar://", StringComparison.OrdinalIgnoreCase) && _avatarResolver.TryResolve(source, out var image)
            ? image
            : HavenPackagedSvgResolver.Resolve(source, target);

    private CuiMarkdownView CreateMarkdownView()
    {
        var view = new CuiMarkdownView { BodySize = 15 };
        view.CodeActionRequested += request =>
        {
            if (_closing || !view.IsCurrentOriginalCodeAction(request)) return;
            if (ResolveMessageId(view) is { } messageId)
                CodeActionRequested?.Invoke(this, new ChatTranscriptCodeActionRequest(messageId, request));
        };
        return view;
    }

    private static Guid? ResolveMessageId(Control control)
    {
        for (StyledElement? node = control; node is not null; node = node.Parent)
        {
            if (node.DataContext is ICuiBindingContext context &&
                context.TryGetValue("message.Id", out var raw) &&
                raw is Guid id)
                return id;
        }
        return null;
    }

    private sealed class GeneratedContentSlot(ChatTranscriptCuiView owner) : ContentControl, ICuiTextBindingTarget
    {
        private string _idText = string.Empty;

        public string Text
        {
            get => _idText;
            set
            {
                if (string.Equals(_idText, value, StringComparison.Ordinal)) return;
                _idText = value ?? string.Empty;
                if (owner._closing || owner._generatedContentFactory is null ||
                    !Guid.TryParseExact(_idText, "N", out var messageId))
                {
                    Content = null;
                    return;
                }
                Content = owner._generatedContentFactory(messageId);
            }
        }
    }
}
