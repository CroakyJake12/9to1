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
    internal Guid TabId { get; init; }
    internal Guid ProfileId { get; init; }
    internal string Prefix => $"create-{ProfileId:N}-";
    internal string Output => App switch { "Frame" => "image", "Wave" => "audio", "Motion" => "video", _ => "" };
    internal bool Matches(CreateWorkspaceTarget? other) =>
        other is not null && TabId == other.TabId && ProfileId == other.ProfileId && App == other.App &&
        TargetId == other.TargetId && TargetRevision == other.TargetRevision &&
        Sources is { Length: > 0 } && other.Sources is not null && Sources.SequenceEqual(other.Sources);
}

internal interface ICreateBriefSource
{
    CreateWorkspaceTarget? CaptureBriefTarget();
}

internal sealed record CreativeBriefHost(
    Func<ICreateBriefSource, CancellationToken, Task<bool>> Open,
    Action<ICreateBriefSource> ProjectChanged);

internal static class CreativeBrief
{
    internal static ValueTask Open(ICreateBriefSource source, WorkspaceAction run, CreativeBriefHost host,
        Action<string> status, CancellationToken token) => new(run(async () =>
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (!await host.Open(source, token)) status("Finish your changes and select a saved project to open its brief.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            status("Couldn’t open the brief. Check the current project and try again.");
        }
    }));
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
    private readonly Func<CreateWorkspaceTarget, CancellationToken, Task> _admit;
    private readonly Func<CreateWorkspaceTarget, string, CancellationToken, Task<string>> _draft;
    private readonly Dictionary<(Guid Profile, Guid Tab, string Project), string> _drafts = [];
    private IReadOnlyList<CreateBriefSummary> _history = [];
    private string _savedText = "";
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
        Func<CreateWorkspaceTarget?> captureActiveTarget,
        CakeOS.Cui.Themes.CuiThemePreferenceContext theme,
        Func<CreateWorkspaceTarget, CancellationToken, Task> admit,
        Func<CreateWorkspaceTarget, string, CancellationToken, Task<string>> draft)
    {
        _service = service;
        _captureActiveTarget = captureActiveTarget;
        _admit = admit;
        _draft = draft;
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        _host = new CuiSceneHost(registry);
        Content = _host;
        Capture();
        InitializeAsync(theme);
    }

    public event EventHandler? CloseRequested;
    public new event PropertyChangedEventHandler? PropertyChanged;

    public void OnDrawerOpened() => Capture();
    public void OnActiveContextChanged()
    {
        Capture();
        if (_target is null) CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void Capture()
    {
        CreateWorkspaceTarget? current;
        try { current = _captureActiveTarget?.Invoke(); }
        catch (UnauthorizedAccessException) { current = null; }
        if (current is null || current.TabId == Guid.Empty || current.ProfileId == Guid.Empty ||
            current.Output.Length == 0 || current.TargetRevision == "current" ||
            current.Sources is not { Length: > 0 } || !Guid.TryParse(current.TargetId, out var id) || id == Guid.Empty)
            current = null;
        if (_target?.Matches(current) == true) return;
        var sameProject = current is not null && _target is { } old &&
            current.ProfileId == old.ProfileId && current.TabId == old.TabId &&
            current.App == old.App && current.TargetId == old.TargetId;
        if (_target is { } prior && !sameProject)
        {
            var key = (prior.ProfileId, prior.TabId, prior.TargetId);
            if (_constraints.Length == 0 || _constraints.Trim() == _savedText) _drafts.Remove(key);
            else _drafts[key] = _constraints;
        }
        _workspaceId = null;
        _target = current;
        _comparisonMessage = string.Empty;
        // Keep the text and project history in view during an edit. Only an
        // explicit save may associate the instructions with the new revision.
        if (!sameProject)
        {
            _history = [];
            _savedText = "";
            _constraints = current is null ? "" :
                _drafts.GetValueOrDefault((current.ProfileId, current.TabId, current.TargetId), "");
        }
        _candidates.Clear();
        _status = _service is null ? "Creative briefs are unavailable." :
            current is null ? "Open a saved project in Frame, Wave or Motion to start a brief." :
            sameProject && _constraints.Length > 0 ? "Project updated. Review the instructions before saving a new brief." :
            _constraints.Length > 0 ? "Unsaved instructions. Review them against the current revision." :
            "Save your instructions with this project revision. The project stays unchanged.";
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
        var next = value?.ToString() ?? "";
        if (next == _constraints) return true;
        _constraints = next;
        _status = _constraints.Length > 4096 ? "Use up to 4,096 characters." :
            _constraints.Trim().Length == 0 ? "" :
            HasBrief && _constraints.Trim() == _savedText ? "Saved brief." : "Unsaved instructions.";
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
            "Create.Sources" => _target?.Sources is { } assets
                ? $"{assets.Length} source{(assets.Length == 1 ? "" : "s")} · {_target.Output}" : "",
            "Create.History" => _history,
            "Create.HasHistory" => _history.Count > 0,
            "Create.CanDraft" => IsActionAvailable("create.chat"),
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
        if (item is CreateBriefSummary brief)
        {
            value = path switch
            {
                "Id" => brief.WorkspaceId,
                "Text" => string.Join(Environment.NewLine, brief.Constraints),
                "Label" => brief.UpdatedAt.ToLocalTime().ToString("d MMM yyyy, HH:mm") +
                    (brief.TargetRevision == _target?.TargetRevision ? " · This revision" : " · Earlier revision"),
                "Action" => brief.TargetRevision == _target?.TargetRevision ? "Open brief" : "Reuse instructions",
                _ => null
            };
            return value is not null;
        }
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
        "create.history" => !_busy && _service is not null && _target is not null,
        "create.open" => !_busy && _service is not null && _target is not null && _history.Count > 0,
        "create.chat" => !_busy && _service is not null && _target is not null &&
            _constraints.Length <= 4096 && !string.IsNullOrWhiteSpace(_constraints),
        "create.start-brief" => IsActionAvailable("create.chat") == true && (!HasBrief || _constraints.Trim() != _savedText),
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
            Task Admit(CancellationToken ct) => _admit(target, ct);
            bool Current() => !_disposed && ReferenceEquals(target, _target) && target.Matches(_captureActiveTarget?.Invoke());
            await Admit(token);
            if (!Current()) return;
            var app = target.App.ToLowerInvariant();
            if (command == "create.chat")
            {
                var message = await _draft(target, _constraints.Trim(), token);
                if (Current()) _status = message;
                return;
            }
            if (command == "create.history")
            {
                var items = await _service.ListBriefsAsync(app, target.TargetId, target.Prefix, token);
                if (!Current()) return;
                _history = items;
                _status = items.Count == 0 ? "No saved briefs for this project." :
                    "Open a saved brief or reuse instructions from an earlier revision.";
                return;
            }

            CreateWorkspaceView view;
            if (command == "create.open")
            {
                if (parameter is not string id || !_history.Any(item => item.WorkspaceId == id) ||
                    !id.StartsWith(target.Prefix, StringComparison.Ordinal)) return;
                if (!string.IsNullOrWhiteSpace(_constraints) && _constraints.Trim() != _savedText)
                {
                    _status = "Save or clear your current instructions first.";
                    return;
                }
                view = await _service.OpenWorkspaceAsync(id, token);
                if (!Current()) return;
                if (view.WorkspaceId != id || view.TargetId != target.TargetId || view.App != app ||
                    view.OutputType != target.Output) throw new InvalidDataException();
                if (view.TargetRevision != target.TargetRevision)
                {
                    _workspaceId = null;
                    _candidates.Clear();
                    _comparisonMessage = _savedText = "";
                    _constraints = string.Join(Environment.NewLine, view.Constraints);
                    _status = "Instructions copied. Check the current revision before saving a new brief.";
                    return;
                }
            }
            else if (command == "create.start-brief")
            {
                _status = "Saving brief…";
                Notify();
                var id = target.Prefix + Guid.NewGuid().ToString("N");
                view = await _service.StartBriefAsync(new CreateBriefStartRequest(
                    id, app, target.App == "Frame" ? "asset" : "timeline", target.TargetId, target.TargetRevision,
                    target.Sources!, target.Output, [_constraints.Trim()], target.TargetRevision), Admit, token);
                if (view.WorkspaceId != id) throw new InvalidDataException();
            }
            else if (_workspaceId is { } ws)
            {
                if (command == "create.compare")
                {
                    var pair = await _service.CompareCandidatesAsync(ws, _candidates[^2].CandidateId, _candidates[^1].CandidateId, token);
                    if (Current())
                        _comparisonMessage = $"{pair.LeftVersionLabel} vs {pair.RightVersionLabel}: {pair.Comparison}";
                    return;
                }
                view = command == "create.select" && parameter is string id && _candidates.Any(row => row.CandidateId == id)
                    ? await _service.SelectCandidateAsync(ws, id, token)
                    : await _service.OpenWorkspaceAsync(ws, token);
            }
            else return;
            if (!Current()) return;
            if (!view.WorkspaceId.StartsWith(target.Prefix, StringComparison.Ordinal) || view.App != app ||
                view.TargetId != target.TargetId || view.TargetRevision != target.TargetRevision ||
                view.ProjectRevision != target.TargetRevision || view.OutputType != target.Output ||
                !view.SourceAssets.SequenceEqual(target.Sources!)) throw new InvalidDataException();
            _workspaceId = view.WorkspaceId;
            _savedText = string.Join(Environment.NewLine, view.Constraints);
            if (command is "create.start-brief" or "create.open")
            {
                _constraints = _savedText;
                _drafts.Remove((target.ProfileId, target.TabId, target.TargetId));
                _history = [];
            }
            _comparisonMessage = string.Empty;
            _candidates.Clear();
            foreach (var candidate in view.Candidates)
                _candidates.Add(new(candidate.CandidateId, candidate.VersionLabel,
                    candidate.IsCurrent ? "Current" : candidate.IsInspected ? "Inspecting" : "Candidate",
                    $"{candidate.Format} · {candidate.RenderState}"));
            _status = command == "create.start-brief" ? "Brief saved for this revision." :
                HasCandidate ? "Choose a candidate to inspect." : "Brief opened. The project is unchanged.";
        }
        catch (OperationCanceledException) { if (ReferenceEquals(target, _target)) _status = "Request cancelled."; }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (ReferenceEquals(target, _target)) _status = "Check the project and try again.";
        }
        finally
        {
            _busy = false;
            if (!_disposed) { Capture(); Notify(); }
        }
    }

    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public void Dispose() { if (_disposed) return; _disposed = true; _drafts.Clear(); _history = []; _host.Dispose(); }
}
