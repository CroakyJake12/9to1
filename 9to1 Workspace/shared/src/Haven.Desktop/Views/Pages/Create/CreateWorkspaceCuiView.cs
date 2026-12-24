using System.ComponentModel;
using System.IO;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using HavenOS.Apps.Browse;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Views.Pages.Create;

internal sealed record CreateCandidateRow(string CandidateId, string VersionLabel, string StateLabel, string Summary);
internal sealed record CreateWorkspaceTarget(string TargetId, string TargetRevision);

/// <summary>Customer-facing Creative Brief &amp; Candidates drawer for Frame, Wave,
/// Motion and Sculpt (R-0017 / V10-REQ-00517..00518). Backed by canonical
/// <see cref="ICreateCandidateService"/> via <see cref="V10CreateCandidateService"/>.</summary>
internal sealed class CreateWorkspaceCuiView : ContentControl, IBrowseCompanionDrawer,
    ICuiWritableBindingContext, ICuiActionDispatcher, ICuiActionAvailability,
    ICuiRepeatItemBindingContext, INotifyPropertyChanged, IDisposable
{
    private static readonly string[] AppLabels = ["Frame", "Wave", "Motion", "Sculpt"];
    private static readonly string[] AppKeys = ["frame", "wave", "motion", "sculpt"];
    private static readonly string[] OutputLabels = ["Image", "Audio", "Video", "3D model"];
    private static readonly string[] OutputKeys = ["image", "audio", "video", "3d"];
    private readonly V10CreateCandidateService? _service;
    private readonly Func<CreateWorkspaceTarget?>? _captureActiveTarget;
    private readonly CuiSceneHost _host;
    private readonly List<CreateCandidateRow> _candidates = [];
    private string? _workspaceId;
    private string _app = "frame";
    private string _outputType = "image";
    private string _constraints = string.Empty;
    private string _refineInstruction = string.Empty;
    private string _comparisonMessage = string.Empty;
    private string _selectedCandidateId = string.Empty;
    private string _altCandidateId = string.Empty;
    private string _projectRevision = "rev-1";
    private int _nextCandidateSeq = 1;
    private string _status = "Start a creative brief to generate and compare candidates.";
    private bool _busy;
    private bool _disposed;

    public CreateWorkspaceCuiView(
        V10CreateCandidateService? service,
        Func<CreateWorkspaceTarget?>? captureActiveTarget = null)
    {
        _service = service;
        _captureActiveTarget = captureActiveTarget;
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        _host = new CuiSceneHost(registry);
        Content = _host;
        InitializeAsync();
    }

    public event EventHandler? CloseRequested;
    public new event PropertyChangedEventHandler? PropertyChanged;

    public void OnDrawerOpened() => Notify();
    public void OnActiveContextChanged() => Notify();

    private async void InitializeAsync()
    {
        try
        {
            using var stream = typeof(CreateWorkspaceCuiView).Assembly
                .GetManifestResourceStream("Haven.Desktop.Create.Workspace.cui")
                ?? throw new InvalidDataException("The authored Creative candidates CUI is missing.");
            using var reader = new StreamReader(stream);
            var document = new CuiRichParser().Parse(reader.ReadToEnd(), "CreateWorkspace.cui");
            await Dispatcher.UIThread.InvokeAsync(() =>
                _host.ShowAsync(new CuiNativeScene("create.candidates", "Creative candidates", "Create",
                    document, this, this, ChatComposerReadiness.Instance)));
        }
        catch (Exception exception) { _status = "Creative candidates could not start: " + exception.Message; Notify(); }
    }

    private bool HasBrief => _workspaceId is not null;
    private bool HasCandidate => _candidates.Count > 0;

    public bool TrySetValue(string path, object? value)
    {
        var text = value?.ToString() ?? string.Empty;
        switch (path)
        {
            case "Create.AppIndex":
                if (TryIndex(value, AppKeys.Length, out var appIndex))
                { _app = AppKeys[appIndex]; Notify(); return true; }
                return false;
            case "Create.OutputIndex":
                if (TryIndex(value, OutputKeys.Length, out var outputIndex))
                { _outputType = OutputKeys[outputIndex]; Notify(); return true; }
                return false;
            case "Create.Constraints": _constraints = text; Notify(); return true;
            case "Create.RefineInstruction": _refineInstruction = text; Notify(); return true;
            default: return false;
        }
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Create.Status" => _status,
            "Create.AppOptions" => AppLabels,
            "Create.AppIndex" => Math.Max(0, Array.IndexOf(AppKeys, _app)),
            "Create.OutputOptions" => OutputLabels,
            "Create.OutputIndex" => Math.Max(0, Array.IndexOf(OutputKeys, _outputType)),
            "Create.Constraints" => _constraints,
            "Create.RefineInstruction" => _refineInstruction,
            "Create.HasBrief" => HasBrief,
            "Create.HasCandidate" => HasCandidate,
            "Create.CandidatesHeading" => $"CANDIDATES ({_candidates.Count})",
            "Create.Candidates" => _candidates.ToArray(),
            "Create.HasComparison" => !string.IsNullOrEmpty(_comparisonMessage),
            "Create.ComparisonMessage" => _comparisonMessage,
            "Create.CanStartBrief" => !_busy && _service is not null && !string.IsNullOrWhiteSpace(_constraints),
            "Create.CanGenerate" => !_busy && _service is not null && HasBrief,
            "Create.CanCompare" => !_busy && _service is not null && _candidates.Count >= 2,
            "Create.CanRefine" => !_busy && _service is not null && !string.IsNullOrEmpty(_selectedCandidateId) && !string.IsNullOrWhiteSpace(_refineInstruction),
            "Create.CanCommit" => !_busy && _service is not null && !string.IsNullOrEmpty(_selectedCandidateId),
            "Create.CanExport" => !_busy && _service is not null && !string.IsNullOrEmpty(_selectedCandidateId),
            _ => null
        };
        return value is not null;
    }

    public bool TryGetItemValue(object item, string path, out object? value)
    {
        if (item is CreateCandidateRow row)
        {
            value = path switch
            {
                "cand.CandidateId" => row.CandidateId,
                "cand.VersionLabel" => row.VersionLabel,
                "cand.StateLabel" => row.StateLabel,
                "cand.Summary" => row.Summary,
                _ => null
            };
            return value is not null;
        }
        value = null;
        return false;
    }

    public bool TrySetItemValue(object item, string path, object? value) => false;

    public bool? IsActionAvailable(string command) => command switch
    {
        "create.close" => true,
        "create.start-brief" => !_busy && _service is not null && !string.IsNullOrWhiteSpace(_constraints),
        "create.generate" or "create.alternative" => !_busy && _service is not null && HasBrief,
        "create.compare" => !_busy && _service is not null && _candidates.Count >= 2,
        "create.select" => !_busy && _service is not null && HasCandidate,
        "create.refine" => !_busy && _service is not null && !string.IsNullOrEmpty(_selectedCandidateId) && !string.IsNullOrWhiteSpace(_refineInstruction),
        "create.commit" or "create.plan-export" => !_busy && _service is not null && !string.IsNullOrEmpty(_selectedCandidateId),
        _ => false
    };

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        if (command == "create.close") { CloseRequested?.Invoke(this, EventArgs.Empty); return; }
        if (_service is null) { _status = "Creative candidates service is unavailable right now."; Notify(); return; }

        _busy = true;
        Notify();
        try
        {
            if (command == "create.start-brief")
            {
                var ws = $"create-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds():x}";
                var app = _app.Trim().ToLowerInvariant() is "wave" or "motion" or "sculpt" ? _app.Trim().ToLowerInvariant() : "frame";
                var output = string.IsNullOrWhiteSpace(_outputType) ? "image" : _outputType.Trim();
                var active = _captureActiveTarget?.Invoke();
                var targetId = string.IsNullOrWhiteSpace(active?.TargetId) ? "Workspace" : active!.TargetId.Trim();
                var targetRevision = string.IsNullOrWhiteSpace(active?.TargetRevision) ? "current" : active!.TargetRevision.Trim();
                var constraints = _constraints.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                var view = await _service.StartBriefAsync(new CreateBriefStartRequest(
                    ws, app, "asset", targetId, targetRevision,
                    [new CreateSourceAsset(targetId, output, targetRevision)],
                    output, constraints, targetRevision), token);
                _workspaceId = ws;
                _candidates.Clear();
                _nextCandidateSeq = 1;
                foreach (var c in view.Candidates)
                    _candidates.Add(new(c.CandidateId, c.VersionLabel, c.IsCurrent ? "Current" : "Candidate", $"{c.Format} · {c.RenderState}"));
                _selectedCandidateId = _candidates.FirstOrDefault()?.CandidateId ?? string.Empty;
                _status = view.Message;
            }
            else if (command is "create.generate" or "create.alternative" && _workspaceId is { } ws)
            {
                var seq = _nextCandidateSeq++;
                var id = $"cand-{seq}";
                var label = $"v{seq}";
                var format = _app.Equals("wave", StringComparison.OrdinalIgnoreCase) ? "wav"
                    : _app.Equals("motion", StringComparison.OrdinalIgnoreCase) ? "mp4"
                    : _app.Equals("sculpt", StringComparison.OrdinalIgnoreCase) ? "glb" : "png";
                var request = new CreateCandidateGenerateRequest(id, label, _outputType, $"preview://{ws}/{id}", ["play", "pause"], "complete", format, true);
                var candidate = command == "create.generate"
                    ? await _service.GenerateCandidateAsync(ws, request, token)
                    : await _service.CreateAlternativeAsync(ws, request, token);
                _candidates.Add(new(candidate.CandidateId, candidate.VersionLabel, candidate.IsCurrent ? "Current" : "Candidate", $"{candidate.Format} · {candidate.RenderState}"));
                if (string.IsNullOrEmpty(_selectedCandidateId)) _selectedCandidateId = candidate.CandidateId;
                else _altCandidateId = candidate.CandidateId;
                _status = candidate.Message;
            }
            else if (command == "create.select" && parameter is string pickId && _workspaceId is { } selWs)
            {
                var selected = await _service.SelectCandidateAsync(selWs, pickId, token);
                _selectedCandidateId = selected.InspectedCandidateId ?? pickId;
                _status = selected.Message;
            }
            else if (command == "create.compare" && _workspaceId is { } cmpWs && _candidates.Count >= 2)
            {
                var left = _candidates[^2].CandidateId;
                var right = _candidates[^1].CandidateId;
                var compare = await _service.CompareCandidatesAsync(cmpWs, left, right, token);
                _comparisonMessage = $"{compare.LeftVersionLabel} vs {compare.RightVersionLabel}: {compare.Comparison}";
                _status = compare.Message;
            }
            else if (command == "create.refine" && _workspaceId is { } refWs && !string.IsNullOrEmpty(_selectedCandidateId))
            {
                var seq = _nextCandidateSeq++;
                var id = $"cand-{seq}";
                var refine = await _service.RefineCandidateAsync(refWs, _selectedCandidateId,
                    new CreateCandidateRefineRequest(id, $"v{seq}-refined", _refineInstruction.Trim(), _outputType, $"preview://{refWs}/{id}", ["play", "pause"], "complete", "png", true), token);
                _candidates.Add(new(refine.CandidateId, refine.VersionLabel, "Refined", refine.RefineInstruction ?? string.Empty));
                _selectedCandidateId = refine.CandidateId;
                _refineInstruction = string.Empty;
                _status = refine.Message;
            }
            else if (command == "create.commit" && _workspaceId is { } comWs && !string.IsNullOrEmpty(_selectedCandidateId))
            {
                var nextRev = $"rev-{_nextCandidateSeq + 1}";
                var committed = await _service.ApplyOrSaveCandidateAsync(comWs, _selectedCandidateId,
                    new CreateCandidateCommitRequest("save", _projectRevision, nextRev, false, null, false, null), token);
                _projectRevision = committed.ProjectRevision;
                _status = committed.Message;
            }
            else if (command == "create.plan-export" && _workspaceId is { } expWs && !string.IsNullOrEmpty(_selectedCandidateId))
            {
                var export = await _service.PlanExportAsync(expWs, new CreateExportPlanRequest(
                    $"exp-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds():x}", _selectedCandidateId, "Files/Exports",
                    new Dictionary<string, string> { ["format"] = "png" }, "png"), token);
                _status = $"Export planned ({export.Format}) to {export.Destination}.";
            }
        }
        catch (Exception exception) { _status = exception.Message; }
        finally { _busy = false; Notify(); }
    }

    private static bool TryIndex(object? value, int count, out int index)
    {
        index = -1;
        if (value is int typed) index = typed;
        else if (value is string text && int.TryParse(text, System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out var parsed)) index = parsed;
        return index >= 0 && index < count;
    }

    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public void Dispose() { if (_disposed) return; _disposed = true; _host.Dispose(); }
}
