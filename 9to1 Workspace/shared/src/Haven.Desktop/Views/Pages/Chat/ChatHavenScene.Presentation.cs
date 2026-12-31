using PropertyChangedEventArgs = System.ComponentModel.PropertyChangedEventArgs;
using Avalonia.Threading;
using Haven.Core;
using Haven.UI;
using Haven.UI.Components;

namespace Haven.Desktop.Views.Pages.Chat;

internal sealed partial class ChatHavenScene
{
    private readonly Dictionary<Guid, ToolActivity> _presentedActivities = [];
    private readonly ChatConversationHeaderBindings _headerBindings = new();
    private readonly object _headerCloseGate = new();
    private Task? _headerInitialization, _headerClose, _headerRelease;
    private bool _headerReleased;
    private double _toolsHostWidth, _toolsHostHeight;
    internal ChatConversationHeaderCuiView HeaderView { get; private set; } = null!;
    internal ChatConversationToolsCuiView ToolsView { get; private set; } = null!;
    internal ChatTranscriptCuiView? TranscriptView { get; private set; }
    internal global::Haven.UI.Components.NativeHost HeaderHost { get; private set; } = null!;
    internal global::Haven.UI.Components.NativeHost ToolsHost { get; private set; } = null!;
    internal global::Haven.UI.Components.NativeHost? TranscriptHost { get; private set; }
    internal Container ConversationViewport { get; private set; } = null!;
    internal Container ConversationBody { get; private set; } = null!;
    private double _readingClearance = 12d;
    internal void UseHostModelPicker() => _headerBindings.UseHostModelPicker();
    internal Task HeaderInitialization => _headerInitialization!;
    internal bool IsFollowingLatest => TranscriptView?.IsFollowingLatest ?? ChatTranscriptScrollPolicy.ShouldFollow(
        ConversationViewport.MaxScrollY, ConversationViewport.ScrollY);

    private void InitializeConversationPresentation(CakeOS.Cui.Themes.CuiThemePreferenceContext? interfaceTheme = null)
    {
        HeaderHost = Root.DescendantsAndSelf().OfType<global::Haven.UI.Components.NativeHost>().Single(item => item.Name == "ConversationHeaderHost");
        ToolsHost = Root.DescendantsAndSelf().OfType<global::Haven.UI.Components.NativeHost>().Single(item => item.Name == "ConversationToolsHost");
        ConversationViewport = Root.DescendantsAndSelf().OfType<Container>().Single(item => item.Name == "ConversationViewport");
        ConversationBody = Root.DescendantsAndSelf().OfType<Container>().Single(item => item.Name == "ConversationBody");
        HeaderView = new ChatConversationHeaderCuiView(_headerBindings);
        ToolsView = new ChatConversationToolsCuiView(_headerBindings, ComposerView);
        _headerBindings.ReturnToLatest = ScrollToEnd;
        if (_content is { } owner)
        {
            _headerBindings.BindTaskControls(owner.Composer, owner.HasTask);
            _headerBindings.OpenOwnerDetails = owner.OpenDetails;
        }
        else
        {
            TranscriptHost = Root.DescendantsAndSelf().OfType<global::Haven.UI.Components.NativeHost>().Single(item => item.Name == "TranscriptHost");
            TranscriptView = new ChatTranscriptCuiView(DispatchTranscriptActionAsync, interfaceTheme, ResolveGeneratedContentControl);
            TranscriptView.SetContentMaxWidth(_contentMaxWidth);
            TranscriptView.SetReadingInset(_readingClearance);
            TranscriptView.CodeActionRequested += OnTranscriptCodeActionRequested;
            TranscriptView.ScrollPositionChanged += OnTranscriptInvalidated;
            _nativeResolver.Register(TranscriptHost, TranscriptView);
            _headerBindings.BindTaskControls(_composerSource, () => _composerSource.TaskActions is { IsApplicable: true });
        }
        ComposerView.Bindings.SetFloatingOptionsEntryPoint(true);
        ComposerView.Bindings.PropertyChanged += OnComposerTaskPresentationChanged;
        _headerInitialization = TranscriptView is null
            ? Task.WhenAll(HeaderView.InitializeAsync(), ToolsView.InitializeAsync())
            : Task.WhenAll(HeaderView.InitializeAsync(), ToolsView.InitializeAsync(), TranscriptView.InitializeAsync());
        _nativeResolver.Register(HeaderHost, HeaderView);
        _nativeResolver.Register(ToolsHost, ToolsView);
        ToolsView.LayoutObserved += OnToolsLayoutObserved;
        // This is the same overflow owner that receives native wheel/touch input. Reading its
        // invalidation never scrolls or reconstructs the transcript.
        ConversationViewport.Invalidated += OnTranscriptInvalidated;
    }

    internal void BindHeaderActions(Func<object, bool> isCurrentContext)
    {
        _headerBindings.IsCurrentContext = isCurrentContext;
        _headerBindings.Refresh();
    }

    internal void BindHeaderModeSwitcher(ChatConversationMode current,
        Func<object, ChatConversationMode, ValueTask> onModeSelected, bool canSwitch = true)
    {
        _headerBindings.ModeSelected = onModeSelected;
        _headerBindings.SetModeSwitcher(available: true, current, canSwitch);
    }

    internal void ClearHeaderModeSwitcher()
    {
        _headerBindings.ModeSelected = null;
        _headerBindings.SetModeSwitcher(available: false, ChatConversationMode.SingleModel, canSwitch: false);
    }

    internal void BindScopedTaskSummary(Func<TaskExecutionSnapshot?> read) => _headerBindings.BindScopedTaskSummary(read);

    internal void BindTaskWorkspaceNavigation(Func<TaskExecutionSnapshot, ValueTask> open)
    {
        _headerBindings.OpenTaskWorkspace = open;
        _headerBindings.Refresh();
    }

    internal void SetConversationHeader(object context, string? title, string? model, bool temporary = false)
    {
        var changed = _headerBindings.IsTemporary != temporary;
        _headerBindings.UpdateConversation(context, temporary ? "Temporary chat" : title, model, temporary);
        if (changed) RefreshMessageActionAvailability();
    }

    internal void SetConversationSummaries(IReadOnlyList<ConversationContextEntry> entries) =>
        _headerBindings.SetSummaries(entries);

    private void OnComposerTaskPresentationChanged(object? sender, PropertyChangedEventArgs args)
    {
        _headerBindings.RefreshTaskControls();
        _headerBindings.RefreshScopedTaskSummary();
    }

    private bool _followRestoredTranscript;
    internal void FollowRestoredTranscript() => _followRestoredTranscript = true;

    private void OnToolsLayoutObserved(object? sender, EventArgs args)
    {
        if (_headerClose is not null) return;
        // The empty chat collapses the transcript viewport. The body
        // still owns the available width for both tools and popovers.
        var bounds = ConversationBody.Bounds;
        // Footer sits in Grid Row 1 below ConversationViewport, so the transcript only needs a
        // light bottom margin instead of reserving the full composer height.
        var clearance = 12d;
        if (_readingClearance != clearance)
        {
            _readingClearance = clearance;
            TranscriptView?.SetReadingInset(clearance);
        }
        // A restored tab can publish its history before its first finite
        // measure. Use the measured tail once, then respect manual scrolling.
        if (_followRestoredTranscript && _content is null && bounds.Height > 0 && _messageOrder.Count > 0)
        {
            _followRestoredTranscript = false;
            ScrollToEnd();
        }
        ToolsView.SetWorkspaceSize(bounds.Width, bounds.Height);
        var scale = ToolsView.InterfaceScale;
        _headerBindings.FitToolLabels(bounds.Width / scale);
        var width = _headerBindings.ToolsWidth * scale;
        _headerBindings.SetToolsClearance(_headerBindings.ToolsWidth + (_hasMessages ? 72 : 8));
        var height = 36 * scale;
        // Only the three affordances occupy native input space. There is no invisible overlay
        // above the rest of the transcript and no extra layout column.
        if (_toolsHostWidth != width) { _toolsHostWidth = width; ToolsHost.SetValue(HavenProperties.Width, HavenLength.Px(width)); }
        if (_toolsHostHeight != height) { _toolsHostHeight = height; ToolsHost.SetValue(HavenProperties.Height, HavenLength.Px(height)); }
    }

    private void RefreshHeaderActivities() => _headerBindings.SetActivities(_presentedActivities.Values);
    private void OnTranscriptInvalidated(object? sender, EventArgs args) => RefreshTranscriptPosition();
    internal void RefreshTranscriptPosition() => _headerBindings.SetReadingEarlier(!IsFollowingLatest);

    internal Task StartHeaderClose()
    {
        lock (_headerCloseGate)
        {
            if (_headerClose is not null) return _headerClose;
            ConversationViewport.Invalidated -= OnTranscriptInvalidated;
            if (TranscriptView is { } transcript)
            {
                transcript.ScrollPositionChanged -= OnTranscriptInvalidated;
                transcript.CodeActionRequested -= OnTranscriptCodeActionRequested;
            }
            ComposerView.Bindings.PropertyChanged -= OnComposerTaskPresentationChanged;
            ToolsView.LayoutObserved -= OnToolsLayoutObserved;
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _headerClose = CloseConversationPresentationAsync(start.Task);
            start.SetResult();
            return _headerClose;
        }
    }

    private async Task CloseConversationPresentationAsync(Task start)
    {
        await start.ConfigureAwait(false);
        var originals = new List<Task>();
        try { originals.Add(ToolsView.CloseAsync()); } catch (Exception cause) { originals.Add(Task.FromException(cause)); }
        try { originals.Add(HeaderView.CloseAsync()); } catch (Exception cause) { originals.Add(Task.FromException(cause)); }
        if (TranscriptView is { } transcript)
            try { originals.Add(transcript.CloseAsync()); } catch (Exception cause) { originals.Add(Task.FromException(cause)); }
        var joined = Task.WhenAll(originals);
        try { await joined.ConfigureAwait(false); }
        catch { if (joined.Exception is { } failures) throw failures; throw; }
    }

    internal Task JoinHeaderCloseAndReleaseAsync()
    {
        lock (_headerCloseGate)
        {
            if (_headerRelease is not null) return _headerRelease;
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _headerRelease = ReleaseHeaderAfterAcknowledgementAsync(start.Task);
            start.SetResult();
            return _headerRelease;
        }
    }

    private async Task ReleaseHeaderAfterAcknowledgementAsync(Task start)
    {
        await start.ConfigureAwait(false);
        await StartHeaderClose().ConfigureAwait(false);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_headerReleased) return;
            _nativeResolver.Unregister(ToolsHost, ToolsView);
            ToolsView.Dispose();
            _nativeResolver.Unregister(HeaderHost, HeaderView);
            HeaderView.Dispose();
            if (TranscriptHost is { } transcriptHost && TranscriptView is { } transcriptView)
            {
                _nativeResolver.Unregister(transcriptHost, transcriptView);
                transcriptView.Dispose();
            }
            _headerReleased = true;
        }).GetTask().ConfigureAwait(false);
    }
}
