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
internal sealed record CreateWorkspaceTarget(string TargetId, string TargetRevision,
    string App = "", string Name = "", CreateSourceAsset[]? Sources = null)
{
    internal string Output => App switch { "Frame" => "image", "Wave" => "audio", "Motion" => "video", _ => "" };
    internal bool Matches(CreateWorkspaceTarget? other) =>
        other is not null && App == other.App && TargetId == other.TargetId && TargetRevision == other.TargetRevision &&
        Sources is { Length: > 0 } && other.Sources is not null && Sources.SequenceEqual(other.Sources);
}

internal interface ICreateBriefSource
{
    CreateWorkspaceTarget? CaptureBriefTarget();
}

/// <summary>Customer-facing Creative Brief &amp; Candidates drawer for Frame, Wave,
/// Motion and Sculpt (R-0017 / V10-REQ-00517..00518). Backed by canonical
/// <see cref="ICreateCandidateService"/> via <see cref="V10CreateCandidateService"/>.</summary>
internal sealed class CreateWorkspaceCuiView : ContentControl, IBrowseCompanionDrawer,
    ICuiWritableBindingContext, ICuiActionDispatcher, ICuiActionAvailability,
    ICuiRepeatItemBindingContext, INotifyPropertyChanged, IDisposable
{
    private readonly V10CreateCandidateService? _service;
    private readonly Func<CreateWorkspaceTarget?>? _captureActiveTarget;
    private readonly CuiSceneHost _host;
    private readonly List<CreateCandidateRow> _candidates = [];
    private string? _workspaceId;
    private CreateWorkspaceTarget? _target;
    private string _constraints = string.Empty;
    private string _comparisonMessage = string.Empty;
    private string _status = string.Empty;
    private bool _busy;
    private bool _disposed;

    public CreateWorkspaceCuiView(
        V10CreateCandidateService? service,
        Func<CreateWorkspaceTarget?>? captureActiveTarget = null,
        CakeOS.Cui.Themes.CuiThemePreferenceContext? theme = null)
    {
        _service = service;
        _captureActiveTarget = captureActiveTarget;
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        _host = new CuiSceneHost(registry);
        Content = _host;
        Capture();
        InitializeAsync(theme);
    }

    public event EventHandler? CloseRequested;
    public new event PropertyChangedEventHandler? PropertyChanged;

    public void OnDrawerOpened() => Capture();
    public void OnActiveContextChanged() => Capture();

    private void Capture()
    {
        CreateWorkspaceTarget? current;
        try { current = _captureActiveTarget?.Invoke(); }
        catch (UnauthorizedAccessException) { current = null; }
        if (current is null || current.Output.Length == 0 || current.TargetRevision == "current" ||
            current.Sources is not { Length: > 0 } || !Guid.TryParse(current.TargetId, out var id) || id == Guid.Empty)
            current = null;
        if (_target?.Matches(current) == true) return;
        _workspaceId = null;
        _target = current;
        _constraints = _comparisonMessage = string.Empty;
        _candidates.Clear();
        _status = _service is null ? "Creative briefs are unavailable." :
            current is null ? "Open a saved project in Frame, Wave or Motion to start a brief." :
            "A brief records your instructions for this revision. It leaves the project unchanged.";
        Notify();
    }

    private async void InitializeAsync(CakeOS.Cui.Themes.CuiThemePreferenceContext? theme)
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
                    document, this, this, ChatComposerReadiness.Instance) { ThemePreference = theme }));
        }
        catch (Exception error) when (error is not OutOfMemoryException) { _status = "Reopen the drawer to retry."; Notify(); }
    }

    private bool HasBrief => _workspaceId is not null;
    private bool HasCandidate => _candidates.Count > 0;

    public bool TrySetValue(string path, object? value)
    {
        if (path != "Create.Constraints" || _busy || _target is null) return false;
        _constraints = value?.ToString() ?? string.Empty;
        Notify();
        return true;
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Create.Status" => _status,
            "Create.Connected" => _service is not null && _target is not null,
            "Create.Idle" => !_busy,
            "Create.Target" => _target is null ? "" : $"{_target.App} · {_target.Name}",
            "Create.Constraints" => _constraints,
            "Create.HasBrief" => HasBrief,
            "Create.HasCandidate" => HasCandidate,
            "Create.CandidatesHeading" => $"CANDIDATES ({_candidates.Count})",
            "Create.Candidates" => _candidates.ToArray(),
            "Create.HasComparison" => !string.IsNullOrEmpty(_comparisonMessage),
            "Create.ComparisonMessage" => _comparisonMessage,
            "Create.CanStartBrief" => IsActionAvailable("create.start-brief"),
            "Create.CanCompare" => IsActionAvailable("create.compare"),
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
                "CandidateId" => row.CandidateId,
                "VersionLabel" => row.VersionLabel,
                "StateLabel" => row.StateLabel,
                "Summary" => row.Summary,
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
        "create.start-brief" => !_busy && _service is not null && _target is not null &&
            _constraints.Length <= 4096 && _constraints.Any(c => c != ';' && !char.IsWhiteSpace(c)),
        "create.refresh" => !_busy && _service is not null && HasBrief,
        "create.compare" => !_busy && _service is not null && _candidates.Count >= 2,
        "create.select" => !_busy && _service is not null && HasCandidate,
        _ => false
    };

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        if (command == "create.close") { CloseRequested?.Invoke(this, EventArgs.Empty); return; }
        if (_disposed || IsActionAvailable(command) != true || _service is null || _target is not { } target) return;
        Capture();
        if (!ReferenceEquals(target, _target)) return;
        _busy = true;
        Notify();
        try
        {
            CreateWorkspaceView view;
            if (command == "create.start-brief")
            {
                var constraints = _constraints.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                view = await _service.StartBriefAsync(new CreateBriefStartRequest(
                    $"create-{Guid.NewGuid():N}", target.App.ToLowerInvariant(), target.App == "Frame" ? "asset" : "timeline",
                    target.TargetId, target.TargetRevision, target.Sources!, target.Output, constraints, target.TargetRevision), token);
            }
            else if (_workspaceId is { } ws)
            {
                if (command == "create.compare")
                {
                    var pair = await _service.CompareCandidatesAsync(ws, _candidates[^2].CandidateId, _candidates[^1].CandidateId, token);
                    if (ReferenceEquals(target, _target))
                        _comparisonMessage = $"{pair.LeftVersionLabel} vs {pair.RightVersionLabel}: {pair.Comparison}";
                    return;
                }
                view = command == "create.select" && parameter is string id && _candidates.Any(row => row.CandidateId == id)
                    ? await _service.SelectCandidateAsync(ws, id, token)
                    : await _service.OpenWorkspaceAsync(ws, token);
            }
            else return;
            if (_disposed || !ReferenceEquals(target, _target)) return;
            if (view.TargetId != target.TargetId || view.TargetRevision != target.TargetRevision ||
                view.ProjectRevision != target.TargetRevision || view.OutputType != target.Output)
                throw new InvalidDataException();
            _workspaceId = view.WorkspaceId;
            _comparisonMessage = string.Empty;
            _candidates.Clear();
            foreach (var candidate in view.Candidates)
                _candidates.Add(new(candidate.CandidateId, candidate.VersionLabel,
                    candidate.IsCurrent ? "Current" : candidate.IsInspected ? "Inspecting" : "Candidate",
                    $"{candidate.Format} · {candidate.RenderState}"));
            _status = HasCandidate ? "Choose a candidate to inspect." : "Brief recorded. No candidates have been added.";
        }
        catch (OperationCanceledException) { if (ReferenceEquals(target, _target)) _status = "Request cancelled."; }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (ReferenceEquals(target, _target)) _status = "Check the project and try again.";
        }
        finally { _busy = false; if (!_disposed) Notify(); }
    }

    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public void Dispose() { if (_disposed) return; _disposed = true; _host.Dispose(); }
}
