using System.Text.Json;

namespace HavenOS.AIStudio;

public sealed partial class StudioCuiBindings
{
    private string _review = "", _caseName = "", _caseInput = "", _expected = "";
    private StudioRun? _baseline;
    private bool CreatingSuite => _review is "Evaluation" or "TestSuite";

    private object? ReviewValue(string path) => path switch
    {
        "ReviewingPackage" => _review is "Install" or "Export",
        "PackageReview" => PackageReview(),
        "ApproveLabel" => _review == "Install" ? "Continue to installation" : "Choose export location",
        "SavedHarness" => !Dirty && _project is { Version: > 0, ProjectType: StudioProjectType.Harness } && _review == "",
        "CreatingSuite" => CreatingSuite,
        "SuiteTitle" => _review == "Evaluation" ? "New evaluation · Match JSON exactly" : "New test suite · Output contains text",
        "CaseName" => _caseName, "CaseInput" => _caseInput, "Expected" => _expected,
        "RecordedRuns" => !Dirty && _resource?.Kind is StudioResourceKind.EvaluationSuite or StudioResourceKind.TestSuite,
        "Baseline" => _baseline is null ? "Choose a run for comparison." : $"Baseline · {RunLabel(_baseline)}",
        _ => null
    };

    private string PackageReview()
    {
        if (_project is not { } project || _review is not ("Install" or "Export")) return "";
        var included = _review == "Export"
            ? $"{project.ProjectFiles?.Count ?? 0} files and {project.Revisions.Count} previous revisions. Review the contents for private data."
            : "Installation requires a separate permission review. This does not invoke the tool.";
        return $"{_review} · {project.Name} · Revision {project.Version}\n{included}\n{PolicyDetails()}\n"
            + string.Join("\n", project.Dependencies.Select(d => $"{d.Kind} · {d.StableId} · {d.VersionPolicy}"));
    }

    private async Task ConfirmPackageAsync(CancellationToken token)
    {
        if (_project is not { Version: > 0 } project || Dirty) return;
        var review = _review;
        _review = "";
        if (review == "Install" && _api.CanInstall && project.ProjectType == StudioProjectType.Tool)
        {
            var installed = await _api.InstallToolAsync(project.ProjectId, project.Version, token);
            if (Success(installed)) Notice("Installation", installed.Value!.Status);
        }
        else if (review == "Export")
        {
            var result = await _api.ExportProjectAsync(project.ProjectId, cancellationToken: token, expectedVersion: project.Version);
            if (Success(result) && await _files.ExportAsync(project.Name + ".json", result.Value!, token))
                Notice("Project exported", $"{project.Name} · Revision {project.Version}");
        }
    }

    private async Task CreateSuiteAsync(CancellationToken token)
    {
        if (!CreatingSuite || _project is not { Version: > 0, ProjectType: StudioProjectType.Harness } project || Dirty) return;
        if (string.IsNullOrWhiteSpace(_caseName) || string.IsNullOrWhiteSpace(_caseInput) || string.IsNullOrWhiteSpace(_expected))
        {
            Notice("Complete the case", "A name, test input and expected output are required.");
            return;
        }
        var name = _caseName.Trim();
        var source = $"AI Studio · {project.Name} · Revision {project.Version}";
        var profile = project.ReadDefinition<HarnessDefinition>()?.RunProfileId;
        StudioResult<StudioResource> created;
        if (_review == "Evaluation")
        {
            try { using var expected = JsonDocument.Parse(_expected); }
            catch (JsonException) { Notice("Check expected output", "Enter a valid JSON value for the exact match."); return; }
            var evaluation = new EvaluationCase(Guid.NewGuid(), name, _caseInput, "{}", _expected, null,
                [], [], null, null, null, source, project.Version);
            created = await _api.CreateEvaluationSuiteAsync(name, new(Guid.NewGuid(), name, project.ProjectId.ToString(),
                "Harness", project.Version, [evaluation], [new(Guid.NewGuid(), EvaluationGraderType.ExactOutput, "{}", true)],
                profile, null, DateTimeOffset.UtcNow, 1), cancellationToken: token);
        }
        else
        {
            var test = new StudioTestCase(Guid.NewGuid(), name, _caseInput, "{}",
                [new("contains", "outputContains", "output", JsonSerializer.Serialize(_expected))], project.Version, source);
            created = await _api.CreateTestSuiteAsync(name, new(Guid.NewGuid(), name, project.ProjectId.ToString(),
                "Harness", project.Version, [test], profile, 1), cancellationToken: token);
        }
        if (!Success(created)) return;
        _page = _review == "Evaluation" ? "Evaluations" : "Test Suites";
        _review = _caseName = _caseInput = _expected = "";
        OpenResource(created.Value!);
        Notice("Suite saved", source);
    }

    private async Task ShowRecordedRunsAsync(CancellationToken token)
    {
        if (_resource is null || Dirty) return;
        string[] summaries;
        if (_resource.Kind == StudioResourceKind.EvaluationSuite)
        {
            var suite = JsonSerializer.Deserialize<EvaluationSuite>(_definition, StudioJson.Options);
            if (suite is null) return;
            var history = await _api.ListEvaluationRunsAsync(suite.EvalSuiteId, token);
            if (!Success(history)) return;
            summaries = history.Value!.Select(r => $"{r.StartedAt.LocalDateTime:g} · Revision {r.TargetRevision} · {r.RunId}\n"
                + string.Join("\n", r.Results.Select(c => $"{c.Status} · {string.Join(", ", c.DeterministicFacts)}"))).ToArray();
        }
        else if (_resource.Kind == StudioResourceKind.TestSuite)
        {
            var suite = JsonSerializer.Deserialize<TestSuite>(_definition, StudioJson.Options);
            if (suite is null) return;
            var history = await _api.ListTestRunsAsync(suite.TestSuiteId, token);
            if (!Success(history)) return;
            summaries = history.Value!.Select(r => $"{r.StartedAt.LocalDateTime:g} · Revision {r.TargetRevision} · {r.RunId}\n"
                + string.Join("\n", r.Results.Select(c => $"{c.Status} · {string.Join(", ", c.Assertions.Select(a => a.Message))}"))).ToArray();
        }
        else return;
        Notice("Recorded runs · Read only", summaries.Length == 0 ? "No runs recorded." : string.Join("\n\n", summaries));
    }

    private async Task CompareRunAsync(StudioRun run, CancellationToken token)
    {
        if (_baseline?.RunId == run.RunId)
        {
            _baseline = null;
            _notice = "";
            return;
        }
        if (_baseline is null || !_observed.Contains(_baseline))
        {
            _baseline = run;
            Notice("Baseline selected", "Choose a different run to compare, or select the same run to clear the baseline.");
            return;
        }
        var result = await _api.CompareAsync(_baseline, run, token);
        if (Success(result))
            Notice("Historical comparison", $"Changes · {string.Join(", ", result.Value!.ChangedFields.DefaultIfEmpty("None"))}\n"
                + $"{RunText(_baseline)}\n\n{RunText(run)}");
    }
}
