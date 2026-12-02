using System.Collections.Frozen;
using System.Text;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Chat;
using Haven.Desktop.Views.Pages.Games;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Services;

/// <summary>A presentation borrower of the original registered project and task owners.
/// The existing Chat producer alone creates Tasks/Runs; the original observation class owns
/// acquisition, event reading, Stop and detachment. This session never writes game source.</summary>
internal sealed partial class GamesOriginalProjectTaskSession : IGamesProjectTaskSession
{
    private sealed record Binding(DeveloperResolvedProject Project, ContainerDefinition Container);
    private sealed class Submission(GamesProjectTaskRequest request, Binding binding, Conversation conversation)
    {
        internal readonly GamesProjectTaskRequest Request = request;
        internal readonly Binding Binding = binding;
        internal readonly Conversation Conversation = conversation;
        internal readonly TaskCompletionSource Acknowledged = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task? Driver;
        internal volatile NewChatOriginalInitialTaskObservation? Observer;
        internal ITaskRunColdOriginalProjectInput? ProjectInput;
        internal volatile bool ProducerEntered, ProducerTerminal, ObserverSettled;
    }

    private readonly object _gate = new();
    private readonly GamesOriginalProjectTaskOwners _owners;
    private readonly Func<CancellationToken, Task> _authorize;
    private readonly Func<GamesProjectTaskSelection, CancellationToken, Task> _admitSelection;
    private readonly Func<string, CancellationToken, Task<DeveloperProjectReference>>? _register;
    private readonly GamesProjectTaskContainerBinding _containers;
    private readonly DesktopOriginalWorkLifetime _work;
    private readonly SemaphoreSlim _bindingSerial = new(1, 1);
    private readonly List<Submission> _submissions = [];
    private IReadOnlyList<ProviderModelDescriptor> _models = [];
    private Binding? _binding;
    private Submission? _current;
    private bool _submissionReserved, _bindingReserved;
    private GamesProjectTaskState _state = new("Bind the saved project and load a configured local model before submitting a task.");

    internal GamesOriginalProjectTaskSession(GamesOriginalProjectTaskOwners owners,
        Func<CancellationToken, Task> authorize,
        Func<GamesProjectTaskSelection, CancellationToken, Task> admitSelection,
        CancellationToken hostLifetime)
    {
        _owners = owners; _authorize = authorize; _admitSelection = admitSelection;
        _register = owners.CreateRegistration(hostLifetime);
        _containers = new(owners.Containers);
        _work = new(DetachObserversAsync, () => Task.CompletedTask);
    }

    public GamesProjectTaskState State
    {
        get
        {
            lock (_gate) return _stopReserved || _stop is { IsCompleted: false }
                ? _state with { Stopping = true, CanSubmit = false } : _state;
        }
    }
    public event EventHandler? StateChanged;

    private void Update(Func<GamesProjectTaskState, GamesProjectTaskState> update)
    {
        lock (_gate) _state = update(_state);
        // A presentation observer cannot strand the genuine source or its cleanup.
        if (StateChanged is { } changed)
            foreach (EventHandler callback in changed.GetInvocationList())
                try { callback(this, EventArgs.Empty); } catch { }
    }

    public Task<IReadOnlyList<ProviderModelDescriptor>> ReadModelsAsync(CancellationToken token) =>
        _work.RunAsync<IReadOnlyList<ProviderModelDescriptor>>(async original =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, original.Token);
            await Acquire(original, () => _authorize(linked.Token)); _owners.DemandSame();
            IReadOnlyList<ProviderModelDescriptor> observed;
            try { observed = await ReadOriginalModelsAsync(original, linked.Token); }
            catch (Exception cause)
            {
                lock (_gate) _models = [];
                Update(state => state with { Message = "The configured model catalogue could not be read: " + cause.Message });
                throw;
            }
            await Acquire(original, () => _authorize(linked.Token)); _owners.DemandSame();
            foreach (var model in observed)
                if (!model.IsLocal || _owners.Models.Find(model.ProviderId) is not { IsLocal: true } provider
                    || provider.Id != model.ProviderId)
                    throw new InvalidDataException("The configured model catalogue returned a different provider identity or locality.");
            var snapshot = Array.AsReadOnly(observed.ToArray());
            lock (_gate) _models = snapshot;
            Update(state => state with { Message = snapshot.Count == 0
                ? "No configured local project-task model is currently available. Configure it through the existing model settings."
                : "Configured local models loaded. Select one and review the project task before submitting." });
            return snapshot;
        });

    public Task BindProjectAsync(GamesProjectTaskSelection selection, CancellationToken token)
    {
        GamesProjectTaskContext.Validate(selection);
        lock (_gate) { DemandNoUnsettledSubmission(); _bindingReserved = true; }
        try { return _work.RunAsync(async original =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, original.Token);
            var entered = false;
            try
            {
                await _bindingSerial.WaitAsync(linked.Token); entered = true;
                await Admit(original, selection, linked.Token);
                var project = await ResolveProjectAsync(original, selection, linked.Token);
                var container = await Acquire(original, () => _containers.GetOrCreateAsync(project,
                    cancellation => _admitSelection(selection, cancellation), linked.Token));
                // Retain actual acknowledged metadata before a later editor/profile check can fail.
                lock (_gate) _binding = new(project, container);
                await Admit(original, selection, linked.Token);
                Update(state => state with { BoundRoot = project.Root.Location, CanSubmit = true,
                    Message = "Saved project and Tasks container bound. This has not started an agent or changed game source." });
            }
            finally
            {
                if (entered) _bindingSerial.Release();
                lock (_gate) _bindingReserved = false;
            }
        }); }
        catch { lock (_gate) _bindingReserved = false; throw; }
    }

    public Task SubmitAsync(GamesProjectTaskRequest request, CancellationToken token)
    {
        var instruction = GamesProjectTaskContext.BuildInstruction(request);
        Binding bound;
        lock (_gate)
        {
            DemandNoUnsettledSubmission();
            bound = _binding ?? throw new InvalidOperationException("Bind this saved Games project before submitting a task.");
            if (!GamesProjectTaskContext.SameRoot(bound.Project.Root.Location, request.Selection.Project.Root))
                throw new InvalidOperationException("The agent binding belongs to another project. Bind the current Games project first.");
            if (!_models.Any(model => ReferenceEquals(model, request.Model)))
                throw new InvalidOperationException("Select a model from this session's observed configured catalogue.");
            _submissionReserved = true;
        }
        var now = DateTimeOffset.UtcNow;
        // A new conversation draft is producer input, not a Task or Run ID. It is never
        // presaved or automatically resubmitted after uncertain acquisition.
        var conversation = new Conversation(Guid.NewGuid(), HavenMode.Tasks, ConversationKind.Task,
            "Games project task", bound.Container.Id, null, false, false, now, now, SpaceId: SpaceRegistry.TasksSpaceId);
        var submission = new Submission(request, bound, conversation);
        try { _ = _work.RunAsync(original => SubmitBodyAsync(original, submission, instruction, token), actual =>
        {
            lock (_gate)
            {
                submission.Driver = actual; _current = submission; _submissions.Add(submission);
                _submissionReserved = false;
            }
        }); }
        catch { lock (_gate) _submissionReserved = false; throw; }
        return AwaitOriginalAcknowledgementAsync(submission.Acknowledged,
            submission.Driver ?? throw new InvalidOperationException("The original project task driver was not retained."));
    }

    internal static async Task AwaitOriginalAcknowledgementAsync(TaskCompletionSource acknowledgement, Task originalDriver)
    {
        // The maintained work owner can retire an admitted driver before its body starts.
        // Observe that SAME driver too; a TCS settled only inside the body would hang forever.
        await Task.WhenAny(acknowledgement.Task, originalDriver);
        if (!acknowledgement.Task.IsCompleted)
        {
            try
            {
                await originalDriver;
                acknowledgement.TrySetException(new InvalidOperationException("The original project task driver ended without an acknowledgement. No automatic retry was made."));
            }
            catch (Exception cause) { acknowledgement.TrySetException(cause); }
        }
        await acknowledgement.Task;
    }

    private async Task SubmitBodyAsync(DesktopOriginalWorkLifetime.Original original,
        Submission submission, string instruction, CancellationToken caller)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, original.Token);
        var token = linked.Token;
        Update(state => state with { Preparing = true, Observing = false, CanSubmit = false, ObservedRoot = submission.Binding.Project.Root.Location,
            AcknowledgedContext = null, Transcript = "", Message = "Preparing the original project task input. No Task acknowledgement has been received." });
        try
        {
            await Admit(original, submission.Request.Selection, token);
            await RevalidateBindingAsync(original, submission.Binding, token);
            var space = await Acquire(original, () => _owners.Spaces.ReadExistingAsync(SpaceRegistry.TasksSpaceId, token));
            if (space is not { IsBuiltIn: true, IsArchived: false, Kind: SpaceKind.Tasks } || space.Id != SpaceRegistry.TasksSpaceId)
                throw new UnauthorizedAccessException("The built-in Tasks Space is unavailable in the original profile.");
            var platform = OperatingSystem.IsWindows() ? CapabilityPlatform.Windows : CapabilityPlatform.Linux;
            var discovered = await Acquire(original, () => _owners.Capabilities.DiscoverAsync(platform, token));
            var capabilities = discovered.Select(ActiveCapability.FromDefinition).ToArray();
            submission.ProjectInput = await PrepareProjectInputAsync(original, submission, token);
            await Admit(original, submission.Request.Selection, token);
            await RevalidateBindingAsync(original, submission.Binding, token);
            await Admit(original, submission.Request.Selection, token);
            var model = submission.Request.Model;
            var observedModel = model.Model with { Name = model.Key, Capabilities = model.Capabilities.ToFrozenSet() };
            Scope(original, () =>
            {
                submission.Observer = new NewChatOriginalInitialTaskObservation(_owners.Chat, original, submission.Conversation.Id,
                    () =>
                    {
                        token.ThrowIfCancellationRequested(); _owners.DemandSame();
                        submission.Request.Selection.PendingAdmission.EnterOriginalProducer();
                        submission.ProducerEntered = true;
                        return _owners.Chat.StartObservedOriginalProjectTaskSendAsync(submission.Conversation,
                            submission.ProjectInput ?? throw new InvalidOperationException("The original project input is unavailable."),
                            instruction, observedModel, EffortLevel.High, capabilities,
                            "Games development", "", DuoMode.Solo, token,
                            filePermission: PermissionMode.Ask, commandPermission: PermissionMode.Ask,
                            browserPermission: PermissionMode.Ask, availableCapabilities: capabilities);
                    }, current => PublishEventAsync(original, submission, current), () => _work.IsRetiring,
                    _owners.Chat.DemandExternalOriginalTaskObservationSourceJoin);
            });
            var actualObserver = submission.Observer
                ?? throw new InvalidOperationException("The original project task observer was not captured.");
            actualObserver.BeginOriginalAcquisition();
            var result = await original.AwaitAsync(actualObserver.ActualObservation);
            if (result?.AcknowledgedContext is { } context) Acknowledge(submission, context);
            submission.ProducerTerminal = result?.Disposition == TaskRunInitialChatObservationDisposition.ProducerTerminal;
            if (!submission.Acknowledged.Task.IsCompleted)
                throw new InvalidOperationException("The original task observation ended without a Task/Run acknowledgement. No automatic retry was made.");
            Update(state => state with { Preparing = false, Observing = false, CanSubmit = false,
                Message = submission.ProducerTerminal
                    ? "The original task producer reached its terminal state. Open the task to review its actual result and proposed changes."
                    : "The task observation detached. Open the original task to inspect its state; its execution was not inferred to have stopped." });
        }
        catch (Exception cause)
        {
            original.Retain(cause);
            submission.Acknowledged.TrySetException(cause);
            Update(state => state with { Preparing = false, Observing = false, CanSubmit = !submission.ProducerEntered,
                Message = (submission.ProducerEntered ? "Original submission needs inspection; it was not retried. " : "Project task was not submitted. ") + cause.Message });
            throw;
        }
        finally
        {
            if (submission.Observer is { } observer)
            {
                var failed = false; Task? close = null;
                try { observer.RequestRetirement(); }
                catch (Exception cause) { original.Retain(cause); failed = true; }
                try { close = observer.CloseAndDrainAsync(); }
                catch (Exception cause) { original.Retain(cause); failed = true; }
                if (close is not null)
                    try { await original.AwaitAsync(close); }
                    catch (Exception cause) { original.Retain(cause); failed = true; }
                if (failed)
                {
                    Update(state => state with { CanSubmit = false, Message = "The original task observation cleanup needs inspection. Its original outcome was retained." });
                    original.ThrowRetained();
                }
            }
            submission.ObserverSettled = true;
            if (submission.ProducerTerminal) Update(state => state with { CanSubmit = true });
        }
    }

    private async Task PublishEventAsync(DesktopOriginalWorkLifetime.Original original, Submission submission, ChatStreamEvent current)
    {
        await PublishOriginalEventWithinAdmissionAsync(original, _authorize, () =>
        {
            if (current.CanonicalTaskContext is { } context) Acknowledge(submission, context);
            else if (submission.Observer?.CurrentAcknowledgedContext is { } acknowledged) Acknowledge(submission, acknowledged);
            var text = current.Kind switch
            {
                ChatStreamEventKind.AssistantDelta => current.Delta,
                ChatStreamEventKind.ToolActivity when current.ToolActivity is { } activity =>
                    "\n" + activity.Title + ": " + activity.Detail + "\n",
                ChatStreamEventKind.PermissionRequired => "\nThe original task is requesting permission. Open its Tasks review before deciding.\n",
                ChatStreamEventKind.PreflightFailed => "\nThe original task reported a model/capability preflight refusal. Open Tasks for its exact result.\n",
                _ => null
            };
            if (text is not null) Update(state => state with { Transcript = state.Transcript + text });
        });
    }

    private void Acknowledge(Submission submission, ProviderExecutionContext context)
    {
        if (context.ContextId != submission.Conversation.Id || context.TaskId == Guid.Empty || context.ExecutionId == Guid.Empty)
            throw new InvalidDataException("The original producer acknowledged a different project task context.");
        lock (_gate)
            if (!ReferenceEquals(_current, submission)) throw new InvalidOperationException("The original task presentation changed.");
        Update(state => state with { AcknowledgedContext = context, Preparing = false, Observing = true,
            ObservedRoot = submission.Binding.Project.Root.Location,
            Message = "Original project task acknowledged. Source changes and command permissions remain subject to the task's existing review." });
        submission.Acknowledged.TrySetResult();
    }

    private void DemandNoUnsettledSubmission()
    {
        if (_submissionReserved || _bindingReserved || _stopReserved || _stop is { IsCompleted: false }
            || _current is { } current && (current.Driver is { IsCompleted: false }
            || current.ProducerEntered && !(current.ProducerTerminal && current.ObserverSettled)))
            throw new InvalidOperationException("The original task is still active or its submission needs inspection. Open or stop that task before submitting another.");
    }
}
