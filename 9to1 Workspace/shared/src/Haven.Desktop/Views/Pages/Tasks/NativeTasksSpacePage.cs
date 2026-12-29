using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.Services;
using Haven.Desktop.ViewModels;

namespace Haven.Desktop.Views.Pages.Tasks;

/// <summary>
/// Platform host for the Haven-native Tasks Space. The retained page owns its
/// actual presentation work, while the existing supplied task callbacks own
/// business work. Presentation custody is not canonical Task/Space admission.
/// </summary>
public sealed class NativeTasksSpacePage : UserControl, IActivatablePage, IDisposable,
    IDesktopOriginalRetirementParticipant, IDesktopOriginalRetirementJoinGuard
{
    private readonly IConversationRepository _conversations;
    private readonly Func<Task> _startBlankTask;
    private readonly Func<string, Task> _invokeTask;
    private readonly Func<Conversation, Task> _openConversation;
    private readonly TasksSpaceHavenScene _scene;
    private readonly DesktopOriginalWorkLifetime _work;
    [ThreadStatic] private static List<NativeTasksSpacePage>? _physicalSources;
    private CancellationTokenSource? _refreshCancellation;
    private IReadOnlyList<Conversation> _recent = [];
    private volatile bool _active = true;
    private long _generation, _refreshEpoch, _instructionRevision;
    private bool _actionPending;

    public NativeTasksSpacePage(
        IConversationRepository conversations,
        Func<Task> startBlankTask,
        Func<string, Task> invokeTask,
        Func<Conversation, Task> openConversation)
    {
        _conversations = conversations ?? throw new ArgumentNullException(nameof(conversations));
        _startBlankTask = startBlankTask ?? throw new ArgumentNullException(nameof(startBlankTask));
        _invokeTask = invokeTask ?? throw new ArgumentNullException(nameof(invokeTask));
        _openConversation = openConversation ?? throw new ArgumentNullException(nameof(openConversation));
        _work = new(StopOriginalPresentationAsync, DetachOriginalPresentationAsync);
        _scene = new TasksSpaceHavenScene(OwnOriginalSceneCallback, DemandOriginalSceneWrite);
        Scene = new HavenSceneControl { Root = _scene.Root };
        AutomationProperties.SetAutomationId(this, "HavenNativeTasksSpacePage");
        AutomationProperties.SetName(this, "9to1 Tasks Space");
        AutomationProperties.SetAutomationId(Scene, "HavenNativeTasksSpaceScene");
        AutomationProperties.SetName(Scene, "One-off delegated tasks");
        Content = Scene;
        _scene.Instruction.TextChanged += OnInstructionChanged;
        _scene.DelegateRequested += OnDelegateRequested;
        _scene.NewBlankTaskRequested += OnNewBlankTaskRequested;
        _scene.RecentTaskRequested += OnRecentTaskRequested;
    }

    public HavenSceneControl Scene { get; }

    private void OnInstructionChanged(object? sender, EventArgs e) =>
        Interlocked.Increment(ref _instructionRevision);

    private bool IsCurrent(long generation) => _active && !_work.IsRetiring &&
        generation == Volatile.Read(ref _generation);

    public Task ActivateAsync(CancellationToken cancellationToken)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_work.IsRetiring) return Task.CompletedTask;
        _active = true;
        Interlocked.Increment(ref _generation);
        return RefreshAsync(cancellationToken);
    }

    public void Deactivate()
    {
        Dispatcher.UIThread.VerifyAccess();
        _active = false;
        Interlocked.Increment(ref _generation);
        Interlocked.Increment(ref _refreshEpoch);
        // Only withdraw/cancel a presentation read. An admitted task handoff
        // retains its caller-owned Task and original business cancellation.
        Interlocked.Exchange(ref _refreshCancellation, null)?.Cancel();
    }

    internal Task RefreshNowAsync(CancellationToken cancellationToken = default) => RefreshAsync(cancellationToken);

    private Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        Dispatcher.UIThread.VerifyAccess();
        var generation = Volatile.Read(ref _generation);
        if (!IsCurrent(generation)) return Task.CompletedTask;
        return _work.RunAsync(async original =>
        {
            Dispatcher.UIThread.VerifyAccess();
            original.BindPublicationGuard(() => IsCurrent(generation));
            if (!original.IsPublicationCurrent) return;
            var refresh = original.CreateOwnedLinkedScope(cancellationToken);
            var token = refresh.Token;
            var epoch = Interlocked.Increment(ref _refreshEpoch);
            bool CurrentRefresh() => original.IsPublicationCurrent && !token.IsCancellationRequested &&
                epoch == Volatile.Read(ref _refreshEpoch);
            Task<IReadOnlyList<Conversation>>? actualRead = null;
            try
            {
                var previous = Interlocked.Exchange(ref _refreshCancellation, refresh);
                previous?.Cancel();
                if (!CurrentRefresh()) return;
                actualRead = InvokePhysicalSource(() => _conversations.GetRecentAsync(HavenMode.Tasks, 40, token));
                var recent = await original.AwaitAsync(actualRead);
                // Preserve the existing legacy list predicate and caller scope;
                // this is not a substitute for the canonical Task observation.
                var rows = recent.Where(item => !item.IsArchived && item.Kind != ConversationKind.Call)
                    .OrderByDescending(item => item.UpdatedAt).ToArray();
                var items = rows.Select(item =>
                    new TasksSpaceRecentItem(item.Id, item.Title, $"Updated {item.UpdatedAt.LocalDateTime:g}")).ToArray();
                await PublishAsync(original, () =>
                {
                    if (!CurrentRefresh()) return;
                    void DemandRefresh()
                    {
                        original.DemandPublication();
                        if (!CurrentRefresh()) throw new InvalidOperationException("The original Tasks refresh changed during publication.");
                    }
                    // Withdraw the old row targets throughout any reentrant
                    // visual reconciliation. Only the completed accepted
                    // current row projection publishes its opening targets.
                    _recent = [];
                    _scene.SetRecent(items, DemandRefresh);
                    DemandRefresh(); _recent = rows;
                    _scene.SetBusy(_actionPending, DemandRefresh);
                    if (!_actionPending) _scene.SetStatus(null, DemandRefresh);
                });
            }
            catch (OperationCanceledException error) when (actualRead?.IsCanceled == true &&
                token.IsCancellationRequested && error.CancellationToken == token)
            {
                // This is the exact canceled owned refresh, not a faulted
                // Task using that token or a cancellation from business work.
                original.ClearCooperativeOwnerCancellation();
            }
            catch (Exception error)
            {
                original.Retain(error);
                await PublishAsync(original, () =>
                {
                    if (CurrentRefresh()) _scene.SetStatus($"Tasks could not refresh: {error.Message}");
                });
            }
            finally
            {
                Interlocked.CompareExchange(ref _refreshCancellation, null, refresh);
                refresh.Dispose(); // The SAME read has settled before its source is released.
            }
        });
    }

    private void OnDelegateRequested(object? sender, string instruction)
    {
        var capturedRevision = Volatile.Read(ref _instructionRevision);
        var capturedText = _scene.Instruction.Text;
        bool SameInstruction() => capturedRevision == Volatile.Read(ref _instructionRevision) &&
            string.Equals(capturedText, _scene.Instruction.Text, StringComparison.Ordinal);
        StartOriginalAction(() => _invokeTask(instruction), "Could not start task", SameInstruction,
            () => { if (SameInstruction()) _scene.ClearInstruction(); });
    }

    private void OnNewBlankTaskRequested(object? sender, EventArgs e) =>
        StartOriginalAction(_startBlankTask, "Could not open task", static () => true);

    private void OnRecentTaskRequested(object? sender, Guid conversationId)
    {
        var conversation = _recent.FirstOrDefault(item => item.Id == conversationId);
        if (conversation is null) return;
        StartOriginalAction(() => _openConversation(conversation), "Could not open task",
            () => _recent.Any(item => ReferenceEquals(item, conversation)));
    }

    private void StartOriginalAction(Func<Task> source, string errorLabel, Func<bool> intentCurrent,
        Action? publishAcknowledged = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        var generation = Volatile.Read(ref _generation);
        if (!IsCurrent(generation) || _actionPending || !intentCurrent()) return;
        _actionPending = true;
        try
        {
            _ = _work.RunAsync(async original =>
            {
                Dispatcher.UIThread.VerifyAccess();
                original.BindPublicationGuard(() => IsCurrent(generation));
                try
                {
                    if (!original.IsPublicationCurrent || !intentCurrent()) return;
                    _scene.SetBusy(true);
                    // Scene callbacks can synchronously change selection or
                    // retire the owner. Never acquire a callback from a replaced
                    // page or row, and never recast a raw callback as a new Task.
                    if (!original.IsPublicationCurrent || !intentCurrent()) return;
                    var actual = InvokePhysicalSource(source);
                    await original.AwaitAsync(actual);
                    // This is the actual caller handoff's completion, not a
                    // provider/run success receipt. A withdrawn input is kept.
                    await PublishAsync(original, () =>
                    {
                        publishAcknowledged?.Invoke();
                        if (original.IsPublicationCurrent) _scene.SetStatus(null);
                    });
                }
                catch (Exception error)
                {
                    original.Retain(error);
                    await PublishAsync(original, () => _scene.SetStatus($"{errorLabel}: {error.Message}"));
                }
                finally
                {
                    _actionPending = false;
                    if (IsCurrent(generation))
                        await PublishAsync(original, () => _scene.SetBusy(_actionPending));
                    else if (_active && !_work.IsRetiring)
                    {
                        // The SAME page may already have reactivated while its
                        // old action was settling. Project only current pending
                        // state through a fresh accepted view original, never
                        // the withdrawn action's result or instruction clear.
                        await original.AwaitAsync(ProjectCurrentBusyAsync());
                    }
                }
            });
        }
        catch
        {
            _actionPending = false;
            throw;
        }
    }

    private Task ProjectCurrentBusyAsync()
    {
        Dispatcher.UIThread.VerifyAccess();
        var generation = Volatile.Read(ref _generation);
        if (!IsCurrent(generation)) return Task.CompletedTask;
        return _work.RunAsync(original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            return PublishAsync(original, () => _scene.SetBusy(_actionPending));
        });
    }

    private void OwnOriginalSceneCallback(Action callback)
    {
        Dispatcher.UIThread.VerifyAccess();
        var generation = Volatile.Read(ref _generation);
        if (!IsCurrent(generation)) return;
        InvokePhysicalSource(() =>
        {
            _work.RunSynchronous(original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                original.RunAcceptedPublicationCallback(callback);
            });
            return true;
        });
    }

    private void DemandOriginalSceneWrite()
    {
        Dispatcher.UIThread.VerifyAccess();
        var original = _work.Executing ?? throw new InvalidOperationException("No original owns this Tasks scene write.");
        original.DemandPublication();
    }

    private Task PublishAsync(DesktopOriginalWorkLifetime.Original original, Action callback)
    {
        var actual = InvokePhysicalSource(() => Dispatcher.UIThread.InvokeAsync(() =>
            InvokePhysicalSource(() =>
            {
                original.RunAcceptedPublicationCallback(callback);
                return true;
            })).GetTask());
        return original.AwaitAsync(actual);
    }

    private T InvokePhysicalSource<T>(Func<T> source)
    {
        var stack = _physicalSources ??= [];
        stack.Add(this);
        try { return source(); }
        finally { stack.RemoveAt(stack.Count - 1); }
    }

    internal Task? OriginalClose => _work.OriginalClose;
    internal bool IsOriginalClosePrepared
    {
        get
        {
            Dispatcher.UIThread.VerifyAccess();
            return !_work.IsRetiring && !_actionPending && _work.HasQuiescentOriginalLedger &&
                string.IsNullOrEmpty(_scene.Instruction.Text);
        }
    }

    internal Task<bool> PrepareToCloseAsync(CancellationToken caller = default)
    {
        Dispatcher.UIThread.VerifyAccess();
        caller.ThrowIfCancellationRequested();
        if (IsOriginalClosePrepared) return Task.FromResult(true);
        // No Window-specific dialog is invented for Android or an inactive
        // retained tab. Close must not submit or discard an instruction.
        if (_active && !_work.IsRetiring)
            OwnOriginalSceneCallback(() => _scene.SetStatus(!string.IsNullOrEmpty(_scene.Instruction.Text)
                ? "Your task instruction is kept. Clear it explicitly before closing this Tasks view."
                : "A Tasks operation is pending or unresolved. Wait for it to settle before closing."));
        return Task.FromResult(false);
    }

    public void DemandExternalOriginalRetirementJoin()
    {
        if (_physicalSources?.Any(owner => ReferenceEquals(owner, this)) == true)
            throw new InvalidOperationException("An actual Tasks source callback cannot join its encompassing retirement.");
        _work.DemandExternalClose();
    }

    public void RequestRetirement()
    {
        if (_work.IsRetiring) return;
        // Ordinary tab/window closure first uses the typed reversible
        // preflight. Do not silently seal an unprepared abandoned page either.
        if (!IsOriginalClosePrepared)
            throw new InvalidOperationException("The original Tasks instruction or operation is not prepared for close.");
        _work.RequestRetirement();
    }

    public Task CloseAndDrainAsync()
    {
        DemandExternalOriginalRetirementJoin();
        RequestRetirement();
        return _work.CloseAndDrainAsync();
    }

    private Task StopOriginalPresentationAsync() =>
        InvokePhysicalSource(() => Dispatcher.UIThread.InvokeAsync(() => _work.RunCloseCallback(() =>
        {
            Deactivate();
            _scene.Instruction.TextChanged -= OnInstructionChanged;
            _scene.DelegateRequested -= OnDelegateRequested;
            _scene.NewBlankTaskRequested -= OnNewBlankTaskRequested;
            _scene.RecentTaskRequested -= OnRecentTaskRequested;
        })).GetTask());

    private Task DetachOriginalPresentationAsync() =>
        InvokePhysicalSource(() => Dispatcher.UIThread.InvokeAsync(() => _work.RunCloseCallback(() =>
        {
            // Physical destruction happens only after the real owning
            // originals, independent raw stages and stop have settled.
            if (ReferenceEquals(Scene.Root, _scene.Root)) Scene.Root = null;
            _scene.Dispose();
            if (ReferenceEquals(Content, Scene)) Content = null;
            _recent = [];
        })).GetTask());

    public void Dispose() => RequestRetirement();
}
