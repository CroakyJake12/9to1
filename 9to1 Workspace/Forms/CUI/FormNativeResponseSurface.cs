using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core.Forms;

namespace HavenOS.Forms;

public sealed record FormNativeResponseOpenResult(bool Success, string? Code, FormNativeResponseSurface? Surface);

/// <summary>Durable authenticated respondent controls. The canonical service owns answer validation,
/// timing, marking and persistence. Local drafts never masquerade as saved response state.</summary>
public sealed class FormNativeResponseSurface : ICuiBindingContext, ICuiActionDispatcher, ICuiActionAvailability, IDisposable
{
    private readonly FormResponseSessionService _sessions;
    private readonly FormResponsePresentation _project;
    private readonly FormResponseSessionScope _scope;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<Guid, JsonElement> _drafts = [];
    private readonly Dictionary<Guid, string> _fieldErrors = [];
    private readonly IFormDataReferenceLookupSource? _referenceLookup;
    private const string InvalidFieldMessage = "This answer could not be saved. Check its format and requirements.";
    private readonly List<FormNativeAnswerInput> _inputs = [];
    private readonly List<Action> _detachButtons = [];
    private CuiContainerControl? _root;
    private bool _busy;
    private bool _conflicted;
    private bool _reviewing;
    private bool _disposed;
    public FormResponse? Response { get; private set; }
    public string? StatusCode { get; private set; }
    public bool IsBusy => _busy;
    public bool ReturnToAttempts => _project.Screens.ReturnToAttempts;
    public int UnsavedAnswerCount => _drafts.Count;

    private FormNativeResponseSurface(FormResponseSessionService sessions, FormResponseDefinitionResult loaded, IFormDataReferenceLookupSource? referenceLookup)
    {
        _sessions = sessions; _referenceLookup = referenceLookup;
        _project = loaded.Presentation!;
        _scope = loaded.Scope!;
        Response = loaded.Response!;
        FormNativePreview.RequireNativeLayout(_project.Fields, _project.Pages, _project.ComponentCount, _project.Theme, referenceLookup is not null);
    }

    public static Task<FormNativeResponseOpenResult> OpenAsync(FormResponseSessionService sessions,
        Guid formID, Guid responseID, CancellationToken token = default)
        => OpenAsync(sessions, formID, responseID, token, null);

    public static async Task<FormNativeResponseOpenResult> OpenAsync(FormResponseSessionService sessions,
        Guid formID, Guid responseID, CancellationToken token, IFormDataReferenceLookupSource? referenceLookup)
    {
        var loaded = await sessions.ReadSessionAsync(formID, responseID, token);
        if (!loaded.Success) return new(false, loaded.Code, null);
        try { return new(true, null, new(sessions, loaded, referenceLookup)); }
        catch (NotSupportedException) { return new(false, "CapabilityUnavailable", null); }
    }

    public void Register(CuiControlRegistry registry)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        registry.RegisterObjectRenderer("forms.response", _ => CreateControl());
    }
    public CuiDocument CreateDocument() => new CuiRichParser().Parse(
        "<Cui><Object id=\"durable-response\" type=\"forms.response\" /></Cui>", "FormsResponse.cui");

    private Control CreateControl()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_root is not null) throw new InvalidOperationException("A response surface belongs to one native mount.");
        _root = FormControls.Group(new FormLayout(Gap: 12));
        _root.DetachedFromVisualTree += Detached;
        Rebuild();
        return _root;
    }
    private void Detached(object? sender, Avalonia.VisualTreeAttachmentEventArgs args) => Dispose();

    private void Rebuild()
    {
        if (_root is null) return;
        foreach (var input in _inputs) input.Dispose();
        _inputs.Clear();
        foreach (var detach in _detachButtons) detach();
        _detachButtons.Clear(); FormControls.Clear(_root);
        if (_disposed || Response is not { } response) return;
        _root.AddChild(FormControls.Label(_project.Title));
        if (response.State == FormResponseState.Submitted)
        {
            _root.AddChild(new CuiMarkdownView { Text = _project.Screens.Completion });
            _root.AddChild(FormControls.Label($"Submitted {response.SubmittedAt?.ToLocalTime():g} · {response.Answers.Count} answers"));
            _root.AddChild(FormControls.Label($"Response reference {response.ResponseID:D}"));
            if (response.DataWriteState == FormResponseDataWriteState.Pending)
                _root.AddChild(FormControls.Label("Data update pending"));
            if (response.AwardedPoints is { } score && response.MaximumPoints is { } maximum)
                _root.AddChild(FormControls.Label($"Result · {score} / {maximum}"));
            else if (_project.Mode != FormModeKind.Form)
                _root.AddChild(FormControls.Label("No overall score has been released."));
            foreach (var entry in FormResponseReview.Entries(_project, response))
            {
                var card = FormControls.Group();
                card.AddChild(FormControls.Label(entry.Question));
                card.AddChild(FormControls.Label(entry.Answer));
                if (entry.Mark is { } mark)
                    card.AddChild(FormControls.Label(mark.Outcome == FormMarkingOutcome.NeedsReview
                        ? "Awaiting review" : $"{mark.AwardedPoints} / {mark.MaximumPoints}"));
                _root.AddChild(card);
            }
            return;
        }
        if (_project.Mode == FormModeKind.Quiz &&
            FormResponseReview.ReleasedFeedback(_project.Fields, response) is { Length: > 0 } feedbackText)
            _root.AddChild(FormControls.Label(feedbackText));
        if (_reviewing)
        {
            _root.AddChild(FormControls.Label("Review submission"));
            var answers = response.Answers.ToDictionary(item => item.FieldID);
            FormField[] missing = _project.Mode == FormModeKind.Quiz ? [] : _project.Fields
                .Where(field => field.Required && !answers.ContainsKey(field.FieldID)).ToArray();
            _root.AddChild(FormControls.Label($"{answers.Count} answers · {missing.Length} required questions unanswered"));
            foreach (var field in missing) _root.AddChild(FormControls.Label(field.Label));
            var questions = _project.Fields.ToDictionary(field => field.FieldID);
            foreach (var answer in response.Answers)
            {
                var question = questions[answer.FieldID];
                _root.AddChild(FormControls.Label(question.Label));
                _root.AddChild(FormControls.Label(FormResponseReview.Answer(question, answer.Value)));
            }
            AddButton("Cancel", "CancelReview");
            if (missing.Length == 0) AddButton("Submit answers", "Submit");
            if (_conflicted) AddButton("Check result", "Reload");
            var feedback = FormControls.Label();
            feedback.Name = "response-status";
            _root.AddChild(feedback);
            RefreshStatus();
            return;
        }
        if (_project.TimeLimit is { } limit)
            _root.AddChild(FormControls.Label($"Time limit · {limit.TotalMinutes:g} minutes · Due {(response.StartedAt + limit).ToLocalTime():g}"));
        if (_project.Mode == FormModeKind.Quiz && response.CurrentFieldID is null)
            _root.AddChild(FormControls.Label($"Ready to submit · {response.Answers.Count} answers saved."));
        foreach (var page in _project.Pages)
        {
            if (_project.Mode == FormModeKind.Quiz && !page.Children.Any(child => child.ID == response.CurrentFieldID))
                continue;
            var pagePanel = FormControls.Group(page.Layout);
            pagePanel.AddChild(FormControls.Label(page.Title));
            CuiContainerControl fields = pagePanel;
            if (page.Layout.Columns > 1)
            {
                fields = new FormNativePageColumns(page.Layout.Columns, (double)page.Layout.Gap);
                pagePanel.AddChild(fields);
            }
            foreach (var child in page.Children)
            {
                var field = _project.Fields.Single(field => field.FieldID == child.ID);
                if (_project.Mode == FormModeKind.Quiz && response.State != FormResponseState.Submitted
                    && response.CurrentFieldID != field.FieldID) continue;
                var value = _drafts.TryGetValue(field.FieldID, out var draft) ? draft
                    : response.Answers.SingleOrDefault(answer => answer.FieldID == field.FieldID)?.Value;
                var input = FormNativeAnswerInput.Create(field, value, answer =>
                {
                    if (_disposed || _busy || _conflicted || Response?.State != FormResponseState.InProgress) return;
                    _drafts[field.FieldID] = answer.Clone();
                    StatusCode = "UnsavedAnswers";
                    RefreshStatus();
                }, _referenceLookup is null ? null : (columnID, inputAlive, token) =>
                    _referenceLookup.OpenForOriginalResponseAsync(response.FormID, response.ResponseID,
                        field.FieldID, columnID, _scope.Actor,
                        () => !_disposed && !_conflicted && Response?.FormVersionID == response.FormVersionID
                            && Response.State == FormResponseState.InProgress && inputAlive(), token));
                AutomationProperties.SetName(input.Control, field.Label);
                AutomationProperties.SetHelpText(input.Control, string.Join(" ",
                    new[] { field.Required ? "Required." : null, field.Help, _fieldErrors.GetValueOrDefault(field.FieldID) }.Where(text => !string.IsNullOrWhiteSpace(text))));
                input.Control.IsEnabled = !_busy && !_conflicted && response.State == FormResponseState.InProgress;
                _inputs.Add(input);
                var group = FormControls.Group(field.Layout);
                group.AddChild(FormControls.Label(field.Label + (field.Required ? " *" : "")));
                if (!string.IsNullOrWhiteSpace(field.Help)) group.AddChild(FormControls.Label(field.Help));
                group.AddChild(input.Control);
                if (_fieldErrors.TryGetValue(field.FieldID, out var fieldError))
                    group.AddChild(FormControls.Label(fieldError));
                if (response.ReleasedResults.TryGetValue(field.FieldID, out var mark))
                    group.AddChild(FormControls.Label($"{mark.AwardedPoints} / {mark.MaximumPoints}"));
                group.Name = "field-" + field.FieldID.ToString("N");
                fields.AddChild(group);
            }
            _root.AddChild(pagePanel);
        }
        AddButton("Save answers", "Save");
        if (_project.Mode == FormModeKind.Quiz) AddButton("Next question", "Advance");
        AddButton("Review submission", "Review");
        AddButton("Reload saved answers (discard local edits)", "Reload");
        var status = FormControls.Label();
        status.Name = "response-status";
        _root.AddChild(status);
        RefreshStatus();
    }
    private void AddButton(string label, string action)
    {
        var button = FormControls.Action(label);
        button.IsVisible = button.IsEnabled = IsActionAvailable(action) == true;
        async void Click(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
        {
            if (button.IsEffectivelyEnabled && IsActionAvailable(action) == true) await DispatchAsync(action, null);
        }
        button.Click += Click;
        _detachButtons.Add(() => { button.Click -= Click; button.IsEnabled = false; });
        _root!.AddChild(button);
    }
    private void RefreshStatus()
    {
        if (_root?.AuthoredChildren.OfType<TextBlock>().SingleOrDefault(block => block.Name == "response-status") is { } status)
            status.Text = StatusCode switch
            {
                "UnsavedAnswers" => "Answers have not been saved.",
                "RevisionConflict" => "This response changed elsewhere. Local edits are retained. Reload to continue.",
                "ValidationFailed" or "InvalidAnswer" => "An answer could not be saved. Check your answers; local edits are retained.",
                null => _reviewing ? "Answers saved. Check your response before submitting." :
                    Response?.Answers.Count > 0 ? "Answers saved" : "Response started",
                "SaveOutcomeUnknownReloadRequired" => "The save could not be confirmed. Reload saved answers before continuing.",
                "IntegrityPolicyViolation" => "This attempt cannot continue. Check the time limit and attempt rules.",
                "FormClosed" => "This form is closed. Local edits have not been saved.",
                _ => "An answer could not be saved. Check your answers; local edits are retained."
            };
    }
    public bool TryGetValue(string path, out object? value)
    {
        value = path == "Status" ? StatusCode : null;
        return path == "Status";
    }
    public bool? IsActionAvailable(string action) => !_disposed && !_busy && Response is { State: FormResponseState.InProgress } response
        && (action == "Reload" || _reviewing && action == "CancelReview" ||
            !_conflicted && (action switch
            {
                "Review" => !_reviewing && response.CurrentFieldID is null,
                "Submit" => _reviewing && response.CurrentFieldID is null,
                "Save" => !_reviewing && (_project.Mode != FormModeKind.Quiz || response.CurrentFieldID is not null),
                "Advance" => !_reviewing && _project.Mode == FormModeKind.Quiz && response.CurrentFieldID is not null,
                _ => false
            }));

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        if (parameter is not null || IsActionAvailable(command) != true) throw new InvalidOperationException("Response action is unavailable.");
        if (command == "CancelReview")
        {
            _reviewing = false;
            Rebuild();
            return;
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var token = linked.Token;
        _busy = true; Rebuild();
        try
        {
            var response = Response!;
            if (command == "Reload")
            {
                var loaded = await _sessions.ReadSessionAsync(response.FormID, response.ResponseID, token, _scope);
                if (_disposed) return;
                if (!loaded.Success) { HandleFailure(loaded.Code); return; }
                if (loaded.Response!.FormVersionID != response.FormVersionID || loaded.Presentation!.ProjectRevision != _project.ProjectRevision)
                    throw new InvalidDataException("The retained response schema changed.");
                _reviewing = false;
                Response = loaded.Response; _drafts.Clear(); _fieldErrors.Clear(); _conflicted = false; StatusCode = null;
                return;
            }
            foreach (var field in _project.Fields)
            {
                if (!_drafts.TryGetValue(field.FieldID, out var draft)) continue;
                response = Response!;
                var saved = await _sessions.AnswerAsync(response.FormID, response.ResponseID, response.Revision,
                    field.FieldID, draft, token, _scope);
                if (_disposed) return;
                if (!saved.Success)
                {
                    if (saved.Code is "ValidationFailed" or "InvalidAnswer")
                        _fieldErrors[field.FieldID] = InvalidFieldMessage;
                    HandleFailure(saved.Code); return;
                }
                Response = saved.Response; _drafts.Remove(field.FieldID); _fieldErrors.Remove(field.FieldID);
            }
            response = Response!;
            if (command == "Review") _reviewing = true;
            if (command is "Advance" or "Submit")
            {
                var completed = command == "Advance"
                    ? await _sessions.AdvanceAsync(response.FormID, response.ResponseID, response.Revision, token, _scope)
                    : await _sessions.SubmitAsync(response.FormID, response.ResponseID, response.Revision, token, _scope);
                if (_disposed) return;
                if (!completed.Success) { HandleFailure(completed.Code); return; }
                Response = completed.Response;
            }
            StatusCode = null;
        }
        catch (OperationCanceledException) { if (!_disposed) { _conflicted = true; StatusCode = "SaveOutcomeUnknownReloadRequired"; } }
        catch (UnauthorizedAccessException) { Dispose(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or JsonException)
        {
            if (!_disposed) { _conflicted = true; StatusCode = "SaveOutcomeUnknownReloadRequired"; }
        }
        finally { _busy = false; if (!_disposed) Rebuild(); }
    }
    private void HandleFailure(string? code)
    {
        StatusCode = code ?? "OperationFailed";
        if (code is "PermissionDenied" or "ResponseUnavailable") { Dispose(); return; }
        if (code is "RevisionConflict" or "FormClosed" or "ResumeDisabled") _conflicted = true;
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _lifetime.Cancel();
        foreach (var input in _inputs) input.Dispose();
        _inputs.Clear();
        foreach (var detach in _detachButtons) detach();
        _detachButtons.Clear(); _drafts.Clear(); _fieldErrors.Clear(); Response = null;
        _lifetime.Dispose();
        if (_root is not null) { _root.DetachedFromVisualTree -= Detached; FormControls.Clear(_root); _root.IsEnabled = false; }
        // A service commit already published before cancellation remains durable; no rollback is claimed.
    }
}
