using HavenOS.Apps.Assistants.Contracts;

namespace HavenOS.Apps.Assistants.NativeUI;

public sealed record AssistantBuildReview(string Status, string? Disclosure = null, string? Proposal = null,
    bool Cloud = false);

public sealed partial class AssistantsCuiBindings
{
    private bool _hasBuildTools;
    private bool _hasProjectOwner;
    private bool _buildBusy;
    private AssistantBuildReview? _buildReview;
    internal string BuildGoal { get; private set; } = "Verify the patch and publish. Suggest one new manual acceptance check for this completed change.";
    internal AssistantBuildReview? BuildReview => _buildReview;

    internal void SetBuildOptions(bool available, bool projects)
    {
        _hasBuildTools = available;
        _hasProjectOwner = projects;
        Refresh();
    }

    internal void ShowBuild(AssistantBuildReview? review, bool busy)
    {
        _buildReview = review;
        _buildBusy = busy;
        Refresh();
    }

    private void RefreshBuild()
    {
        Set("ShowProjectTasks", _hasProjectOwner);
        Set("ShowProjectSetupHint", _hasBuildTools && !_hasProjectOwner);
        Set("ShowBuildTools", _hasBuildTools);
        Set("BuildCheckOpen", _buildReview != null);
        Set("CanCheckBuild", IsActionAvailable("assistants.build.inspect") == true);
        Set("BuildCanRun", IsActionAvailable("assistants.build.run") == true);
        Set("BuildCanSend", IsActionAvailable("assistants.build.save") == true);
        Set("BuildCanStop", _buildBusy);
        Set("BuildCanClose", !_buildBusy && _buildReview != null);
        Set("BuildStatus", _buildReview?.Status ?? "");
        Set("BuildScope", _buildReview?.Disclosure ?? "");
        Set("BuildGoal", BuildGoal);
        Set("BuildNext", _buildReview?.Proposal ?? "");
        Set("BuildRoute", _buildReview?.Cloud == true ? "Run checks with cloud" : "Run checks");
        Set("BuildHasScope", _buildReview?.Disclosure != null);
        Set("BuildHasNext", _buildReview?.Proposal != null);
    }
}

public sealed partial class AssistantsNativeCuiSurface
{
    public delegate Task<AssistantBuildReview> BuildOperation(string command, AssistantConversationBinding binding,
        AssistantModelChoice model, string goal, AssistantBuildReview? previous, Action<string> progress, CancellationToken token);
    private BuildOperation? _buildOperation;
    private CancellationTokenSource? _buildStop;

    public void BindBuildTools(BuildOperation? operation, bool hasProjectOwner)
    {
        if (IsRetiring || _initialization != null || _buildOperation != null)
            throw new InvalidOperationException("Bind Build tools before opening the assistant.");
        _buildOperation = operation;
        Bindings.SetBuildOptions(operation != null, hasProjectOwner);
    }

    private async Task UseBuildAsync(string command, CancellationToken token)
    {
        if (command == "assistants.build.stop") { _buildStop?.Cancel(); return; }
        if (command == "assistants.build.close") { PublishSynchronous(() => Bindings.ShowBuild(null, false)); return; }
        if (_buildOperation is not { } execute || _buildStop != null || CurrentConversationBinding is not { } binding ||
            Bindings.SelectedModel is not { } model) return;
        var previous = Bindings.BuildReview;
        var generation = PresentationGeneration;
        var goal = Bindings.BuildGoal;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, _viewCancellation.Token);
        _buildStop = stop;
        bool Current() => IsPresentationCurrent(binding, generation) && Bindings.SelectedModel == model;
        void Progress(string status)
        {
            if (Current()) PublishSynchronous(() => Bindings.ShowBuild(new(status), true));
        }
        var result = new AssistantBuildReview("Stopped. No further tools will run.");
        try
        {
            Progress("Checking access…");
            result = await SourceAsync(() => execute(command, binding, model, goal, previous, Progress, stop.Token));
        }
        finally
        {
            _buildStop = null;
            if (!IsRetiring) PublishSynchronous(() => Bindings.ShowBuild(Current() ? result : null, false));
        }
    }
}
