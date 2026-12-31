using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>The single real native inline interaction card, mounted by either Chat owner.
/// Optional questions use the same scene owner, separate typed bindings and no permission action.</summary>
internal sealed class ChatPermissionCardCuiView : ContentControl
{
    private readonly CuiSceneHost _host;
    private readonly ChatInlineInteractionCardBindings _bindings;
    private readonly ICuiActionDispatcher _dispatcher;
    private readonly CuiThemePreferenceContext? _theme;
    private readonly object _gate = new();
    private Task<CuiSceneAvailability>? _show;
    private QuestionSceneObservation? _questionScene;
    private Task? _close;
    private volatile bool _closing;

    internal ChatPermissionCardCuiView(ChatPermissionCardBindings bindings, CuiThemePreferenceContext? theme = null)
        : this(bindings, null, theme) { }

    // Chat and Team share one mounted card. Permission-only consumers keep the other overload.
    internal ChatPermissionCardCuiView(ChatPermissionCardBindings bindings, ChatQuestionCardBindings? questions,
        CuiThemePreferenceContext? theme)
    {
        // Commit only the reversible local selection on pointer-down. A rapid
        // move to Submit can then neither cancel the choice on release nor
        // dispatch the previously selected intent. Decisions still require Click.
        var registry = new CuiControlRegistry();
        if (questions is not null)
            registry.ObserveAuthoredControl<Button>("question-option", option => option.ClickMode = ClickMode.Press);
        _host = new CuiSceneHost(registry);
        _bindings = new(bindings, questions);
        _dispatcher = questions is null ? bindings : _bindings;
        _theme = theme;
        HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        Content = _host;
        AutomationProperties.SetAutomationId(this, "ChatPermissionCardCuiView");
        AutomationProperties.SetName(this, questions is null ? "Inline Chat permission" : "Inline Chat interaction");
        IsVisible = false;
    }

    // A CUI layout removes a hidden authored cell from the visual tree.
    // Keep the dock attached so the owner can verify a real question
    // surface before any request is admitted. Only the card collapses.
    private CuiContainerControl? _dock;

    internal Control DockAbove(Control composer)
    {
        var dock = new CuiContainerControl("Vertical Stack");
        dock.AddChild(new CuiMaterialBorder { Child = this });
        dock.AddChild(composer);
        _dock = dock;
        return dock;
    }

    internal Task<CuiSceneAvailability> InitializeAsync(CancellationToken token = default)
    {
        lock (_gate)
        {
            if (_closing) throw new ObjectDisposedException(nameof(ChatPermissionCardCuiView));
            return _show ??= _host.ShowAsync(new CuiNativeScene(
                "chat.permission-card", _bindings.HasQuestionSource ? "Chat interaction" : "Permission", "Chat", ChatPermissionCardCuiDocument.Load(),
                _bindings, _dispatcher, ChatSpacePage.ImmediateReadinessInstance)
            { ThemePreference = _theme, IsPublicationCurrent = () => !_closing }, token);
        }
    }

    internal void Refresh()
    {
        Dispatcher.UIThread.VerifyAccess();
        _bindings.Refresh();
        IsVisible = !_closing && _bindings.HasCurrent;
        _dock?.SetCellGap(IsVisible ? 8 : 0);
    }

    /// <summary>Physical native scene observation only. The actual page/host source
    /// must separately retain the original visible route, tab visit, send and actor.
    /// A host that has not supplied a question source cannot issue this observation.</summary>
    internal sealed class QuestionSceneObservation(ChatPermissionCardCuiView owner, Task<CuiSceneAvailability> show)
    {
        internal ChatPermissionCardCuiView Owner { get; } = owner;
        internal Task<CuiSceneAvailability> Show { get; } = show;
    }

    internal QuestionSceneObservation? CaptureReadyQuestionScene()
    {
        Dispatcher.UIThread.VerifyAccess();
        lock (_gate)
        {
            if (_closing || !_bindings.CanHostQuestion || _show is not { IsCompletedSuccessfully: true } show ||
                show.Result.State != CuiSceneAvailabilityState.Ready || !this.IsAttachedToVisualTree() ||
                !ReferenceEquals(Content, _host) || _host.Content is null) return null;
            return _questionScene ??= new(this, show);
        }
    }

    internal bool IsReadyQuestionScene(QuestionSceneObservation observed)
    {
        Dispatcher.UIThread.VerifyAccess();
        return ReferenceEquals(observed.Owner, this) && ReferenceEquals(observed, CaptureReadyQuestionScene());
    }

    internal Task CaptureOriginalActionSettlement()
    {
        Dispatcher.UIThread.VerifyAccess();
        Task<CuiSceneAvailability>? show;
        lock (_gate) show = _show;
        if (_closing || show is not { IsCompletedSuccessfully: true } || show.Result.State != CuiSceneAvailabilityState.Ready)
            throw new InvalidOperationException("The original permission card scene is unavailable.");
        return _host.CaptureOriginalActionSettlement(show);
    }

    /// <summary>Withdraw admission and publish the same child close before caller joins its originals.
    /// Closing never resolves or cancels the actual remediation implicitly.</summary>
    internal Task CloseAsync()
    {
        lock (_gate)
        {
            if (_close is not null) return _close;
            _closing = true;
            _questionScene = null;
            _bindings.Retire();
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _close = CloseOriginalAsync(start.Task);
            start.SetResult();
            return _close;
        }
    }

    private async Task CloseOriginalAsync(Task start)
    {
        await start.ConfigureAwait(false);
        var actual = _host.CloseOriginalAsync();
        // The guarded host owns and joins its exact original Show and loader action settlement.
        await actual.ConfigureAwait(false);
    }

    internal void Release()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_close is not { IsCompletedSuccessfully: true })
            throw new InvalidOperationException("The original permission card has not acknowledged retirement.");
        Content = null;
        _dock?.Dispose();
        _dock = null;
    }
}
