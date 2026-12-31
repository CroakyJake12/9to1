using HavenOS.Apps.Dev;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private sealed record RunTargetItem(string SelectionKey, string Label, string Details, bool CanSelect);
    private DeveloperRunTargetChoice? _selectedRunTarget;
    private CancellationTokenSource? _manualRunStop;
    public DeveloperManualProcessObservation? OriginalManualRunObservation { get; private set; }
    private readonly List<DeveloperManualProcessObservation> _originalManualRuns = [];
    private ValueTask StopManualRun()
    {
        CancellationTokenSource stop;
        lock (_gate) stop = IsActionAvailable("dev.stop-manual-run") == true && _manualRunStop is { } actual ? actual
            : throw new InvalidOperationException("There is no active manual Run to stop.");
        // Cancellation executes outside the page lock; the original process owner joins its
        // actual stop/exit/pipe tasks and preserves any uncertain outcome.
        InvokeOriginalSource(() => { stop.Cancel(); return true; });
        return ValueTask.CompletedTask;
    }
    private bool IsSelectedRunTargetCurrent(DeveloperResolvedProject project) => _selectedRunTarget is { UnavailableReason: null } selected &&
        selected.Project == project.Reference && DeveloperRunConfigurationSelection.Observe(project) is { Succeeded: true, Value: { } choices } &&
        choices.Any(choice => choice.SelectionKey == selected.SelectionKey && choice.UnavailableReason is null);

    private bool TryGetRunTargetValue(string path, out object? value)
    {
        if (path is not ("RunTargets" or "RunTargetsStatus" or "SelectedRunTargetSummary" or "CanRunSelectedTarget" or "CanStopManualRun"))
        { value = null; return false; }
        var observed = DeveloperRunConfigurationSelection.Observe(_project);
        value = path switch
        {
            "RunTargets" => observed.Value?.Where(choice => choice.UnavailableReason is null)
                .Select(choice => new RunTargetItem(choice.SelectionKey,
                    choice.Configuration.Id + " — " + choice.Configuration.TargetKind,
                    "Select to review the command and working folder.", !_pending)).ToArray() ?? [],
            "RunTargetsStatus" => !observed.Succeeded ? observed.Error!.Message
                : observed.Value!.Any(choice => choice.UnavailableReason is null)
                    ? "Choose a target to review before running."
                    : "No supported run targets in this project.",
            "SelectedRunTargetSummary" => _selectedRunTarget is not { } selected ? ""
                : !IsSelectedRunTargetCurrent(_project) ? "This target changed. Select it again."
                : selected.Summary + "\n" + (_manual && _manualProcessOwner is null ? "Open a session with execution access to run this target."
                    : "Running this command can modify files and invoke programs with your account. Home checks permission before execution."),
            "CanRunSelectedTarget" => IsActionAvailable("dev.run-selected-target"),
            "CanStopManualRun" => IsActionAvailable("dev.stop-manual-run"),
            _ => null
        };
        return true;
    }
    private ValueTask SelectRunTarget(object? parameter)
    {
        long generation; string key;
        lock (_gate)
        {
            if (IsActionAvailable("dev.select-run-target") != true || parameter is not string actual)
                throw new InvalidOperationException("Select an actual declared Run target from this project.");
            generation = _generation; key = actual;
        }
        _work.RunSynchronous(original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation)); original.DemandPublication();
            lock (_gate)
            {
                var observed = DeveloperRunConfigurationSelection.Observe(_project);
                _selectedRunTarget = observed.Value?.SingleOrDefault(choice => choice.SelectionKey == key)
                    ?? throw new InvalidOperationException("This target declaration is no longer current. Inspect the current project configuration.");
                _status = "Review the selected command before running it.";
            }
            NotifyOriginal(original);
        });
        return ValueTask.CompletedTask;
    }

    private ValueTask RunSelectedTargetAsync(CancellationToken token)
    {
        long generation; DeveloperRunTargetChoice selected;
        lock (_gate)
        {
            if (IsActionAvailable("dev.run-selected-target") != true || _selectedRunTarget is not { } target)
                throw new InvalidOperationException("Select a current supported target with its genuine execution owners before running it.");
            generation = _generation; selected = target; _pending = true;
        }
        try
        {
            return new(_work.RunAsync(async original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                try
                {
                    token.ThrowIfCancellationRequested();
                    var project = await ResolveProjectAsync(original, token).ConfigureAwait(false);
                    lock (_gate)
                        if (!ReferenceEquals(_selectedRunTarget, selected) || !IsSelectedRunTargetCurrent(project))
                            throw new InvalidOperationException("The selected Run target changed before admission. Select and inspect it again.");
                    if (_manual)
                    {
                        var owner = _manualProcessOwner ?? throw new InvalidOperationException("The genuine manual process owner is not configured.");
                        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_businessToken);
                        lock (_gate) _manualRunStop = stop;
                        try
                        {
                            await PublishAsync(original, () => _status = "Waiting for the exact manual console Run review in Home. READ/source WRITE approvals do not authorize this command.").ConfigureAwait(false);
                            var observedManual = await original.AwaitAsync(InvokeOriginalSource(() => owner.RunAsync(project, selected,
                                body => InvokeOriginalSource(() => { body(); return true; }), stop.Token))).ConfigureAwait(false);
                            // Preserve output/lifecycle before any presentation or cleanup failure.
                            lock (_gate) { OriginalManualRunObservation = observedManual; _originalManualRuns.Add(observedManual); }
                            var manualProblems = await CaptureBuildProblemsAsync(original, project, observedManual, observedManual.Process).ConfigureAwait(false);
                            await PublishAsync(original, () =>
                            {
                                _project = project; _buildProblems = manualProblems;
                                _processStatus = observedManual.ProcessSucceeded ? "Command completed successfully."
                                    : observedManual.Process is { } process ? $"Exit code {process.ExitCode} · {(process.TimedOut ? "Timed out" : "Check command output")}"
                                    : "No exit status was returned.";
                                _processOutput = observedManual.Process is { } output ? output.StandardOutput +
                                    (string.IsNullOrEmpty(output.StandardError) ? "" : "\n[standard error]\n" + output.StandardError) : "";
                                if (observedManual.OriginalErrors.Count > 0)
                                    _processOutput += (_processOutput.Length == 0 ? "[retained errors]\n" : "\n[retained errors]\n") +
                                        string.Join("\n", observedManual.OriginalErrors.Select(error => error.Message));
                                _status = observedManual.ProcessSucceeded ? "Run completed."
                                    : "Run did not finish successfully. Check the command output.";
                            }).ConfigureAwait(false);
                            foreach (var error in observedManual.OriginalErrors) original.Retain(error);
                        }
                        finally { lock (_gate) _manualRunStop = null; }
                        return;
                    }
                    var context = await CaptureContextAsync(original, token).ConfigureAwait(false);
                    original.DemandPublication();
                    var operation = RunTaskSourceAsync(original, project, context, () => _development.RunInspectedConfigurationAsync(
                        project.Reference, context, selected.Configuration.Id, selected.Configuration.Revision, selected.DefinitionSha256, _businessToken), _businessToken);
                    var observed = DemandValue(await original.AwaitAsync(operation).ConfigureAwait(false));
                    OriginalDeveloperObservation = observed;
                    var buildProblems = await CaptureBuildProblemsAsync(original, project, observed, observed.OriginalProcessResult).ConfigureAwait(false);
                    await PublishAsync(original, () =>
                    {
                        _project = project; SetProcessObservation(observed, buildProblems);
                        _status = observed.RequiresOutcomeInspection ? "Check the run result before trying again."
                            : observed.ProcessSucceeded is true ? "The selected console target completed successfully in the existing task."
                            : observed.ProcessSucceeded is false ? "The selected console target failed or timed out. Inspect its actual output."
                            : "No exit status was returned. Check the command output.";
                    }).ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    original.Retain(error);
                    if (IsCurrent(generation))
                        try { await PublishAsync(original, () => _status = "Run target requires inspection: " + error.Message).ConfigureAwait(false); }
                        catch (Exception publication) { original.Retain(publication); }
                }
                finally
                {
                    lock (_gate) _pending = false;
                    if (IsCurrent(generation))
                        try { await PublishAsync(original, () => { }).ConfigureAwait(false); }
                        catch (Exception error) { original.Retain(error); }
                    original.ThrowRetained();
                }
            }));
        }
        catch { lock (_gate) _pending = false; throw; }
    }
}
