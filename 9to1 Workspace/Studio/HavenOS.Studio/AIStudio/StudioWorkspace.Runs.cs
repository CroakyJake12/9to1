namespace HavenOS.AIStudio;

public sealed partial class StudioCuiBindings
{
    private CancellationTokenSource? _run;
    private Task? _running;
    private readonly List<StudioRun> _observed = [];
    private int _runCount;

    // Return to the 9UI action queue so Stop can cancel the specific invocation.
    private void StartRun(string command, CancellationToken token)
    {
        if (!_api.HasRuntime || _run is not null) return;
        if (command != "RunPlayground" && Dirty)
        {
            Notice("Save the draft first", "Tests use a saved revision.");
            return;
        }
        if (command is "RunPlayground" or "PreviewProject" && string.IsNullOrWhiteSpace(_input))
        {
            Notice("Test input required", "Enter a prompt for this run.");
            return;
        }
        _run = CancellationTokenSource.CreateLinkedTokenSource(token);
        _busy = true;
        _running = ObserveRunAsync(command, _run);
        Notice("Running", "Waiting for Dulche…");
    }

    private async Task ObserveRunAsync(string command, CancellationTokenSource owner)
    {
        await Task.Yield();
        var token = owner.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            switch (command)
            {
                case "RunPlayground" when _page == "Playground":
                    ShowRun(await _api.RunPlaygroundAsync(new(null, null, [], [], new Dictionary<string, string>(),
                        null, _instructions), _input, token));
                    break;
                case "PreviewProject" when _project is { ProjectType: StudioProjectType.Harness } project:
                    ShowRun(await _api.TestProjectAsync(project.ProjectId, cancellationToken: token,
                        expectedVersion: project.Version, input: _input));
                    break;
                case "RunEvaluation" when _resource is { Kind: StudioResourceKind.EvaluationSuite } evaluation:
                    var run = await _api.RunEvaluationAsync(evaluation.ResourceId, cancellationToken: token, expectedVersion: evaluation.Version);
                    if (Success(run))
                        Notice($"{evaluation.Name} · Revision {evaluation.Version}", string.Join("\n", run.Value!.Results.Select(row =>
                            $"{row.Status} · Case {row.CaseId} · Attempt {row.Repetition} · {row.StructuredErrorCode} {string.Join(", ", row.DeterministicFacts)}")));
                    break;
                case "RunTestSuite" when _resource is { Kind: StudioResourceKind.TestSuite } suite:
                    var result = await _api.RunTestSuiteAsync(suite.ResourceId, token, suite.Version);
                    if (Success(result))
                        Notice($"{suite.Name} · Revision {suite.Version}", string.Join("\n", result.Value!.Results.Select(row =>
                            $"{row.Status} · Case {row.CaseId} · {row.StructuredErrorCode} {string.Join(", ", row.Assertions.Select(a => a.Message))}")));
                    break;
                default: Notice("Run unavailable", "Open a saved definition first."); break;
            }
        }
        catch (OperationCanceledException) { Notice("Stopped", "Check any recorded effects before retrying."); }
        catch (Exception) { Notice("Run interrupted", "Check the selected definition and service before trying again."); }
        finally
        {
            _run = null;
            owner.Dispose();
            _busy = false;
            Notify();
        }
    }

    private void ShowRun(StudioResult<StudioRun> result)
    {
        if (!Success(result)) return;
        var run = result.Value!;
        _runCount++;
        _observed.Insert(0, run);
        if (_observed.Count > 25) _observed.RemoveAt(_observed.Count - 1);
        if (_baseline is not null && !_observed.Contains(_baseline)) _baseline = null;
        Notice(run.Status, RunText(run));
    }

    private string RunLabel(StudioRun run)
    {
        var target = run.DefinitionVersion is int version ? $"Revision {version}" : "Playground";
        var model = string.IsNullOrWhiteSpace(run.ModelLabel) ? run.EffectiveModel : run.ModelLabel;
        var duration = run.Duration is TimeSpan elapsed ? $" · {elapsed.TotalSeconds:0.##} s" : "";
        return $"Run {_runCount - _observed.IndexOf(run)} · {target} · {model}{duration}";
    }

    private string RunText(StudioRun run) => $"{RunLabel(run)}\n{run.Output}";
}
