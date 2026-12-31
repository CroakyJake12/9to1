using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using HavenOS.Apps.Dev;
using SourcePage = Haven.Desktop.Views.Pages.WorkspaceEditor.WorkspaceEditorPage;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private IDeveloperToolOwner? _toolOwner;
    private DeveloperDebugSession? _debug;
    private DeveloperToolTarget? _resultTarget;
    private string? _resultSource;
    private DeveloperToolTarget? _serverTarget;
    private LanguageServerCapabilities _capabilities = LanguageServerCapabilities.None;
    private bool _supportsHover, _toolBusy, _toolsOpen, _splitCode;
    private string _toolStatus = "", _watch = "";
    private readonly HashSet<string> _watches = new(StringComparer.Ordinal);
    private readonly List<string> _terminalHistory = [];
    private int _historyPosition;
    private TextBox? _focusedSource;
    private CancellationTokenSource? _cancelTool;
    private sealed record ToolResult(string Key, string Label, string Path, CodeRange? Range, int Caret,
        LanguageServerCompletion? Completion = null);
    private IReadOnlyList<ToolResult> _results = [];

    internal void BindDeveloperTools(IDeveloperToolOwner owner)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_active || _toolOwner is not null)
            throw new InvalidOperationException("Bind project tools once before activation.");
        _toolOwner = owner ?? throw new ArgumentNullException(nameof(owner));
    }

    private DeveloperToolTarget? CodeTarget() => _largeText is null && CurrentSourceTab() is { } tab
        ? new(_project.Reference, tab.Path, tab.Id, CurrentDraftRevision()) : null;

    private bool OffersTool(string action)
    {
        if (!_active || _work.IsRetiring) return false;
        if (action == "cancel") return _toolBusy && _cancelTool is { IsCancellationRequested: false };
        if (_pending || _toolBusy) return false;
        if (action == "close") return _debug is not null;
        if (action == "panel" && (_debug is not null || _toolsOpen)) return true;
        if (action == "previous") return !_manual && _historyPosition > 0;
        if (action == "next") return !_manual && _historyPosition < _terminalHistory.Count;
        if (CodeTarget() is not { } target) return false;
        if (action == "split") return true;
        if (RuntimeSafetyState.IsSafeMode || _toolOwner is not { } owner) return false;
        if (action == "panel") return _debug is not null || owner.HasLanguageServer(target) || owner.HasDebugAdapter(target);
        if (action == "debug") return _debug is null && !IsTabDirty(CurrentSourceTab()!) && owner.HasDebugAdapter(target);
        if (action is "inspect" or "step" or "continue" or "break" or "watch" or "unwatch")
            return _debug is { Connected: true } session && session.Target == target &&
                (action is not ("continue" or "step") || session.Pause is not null);
        if (!owner.HasLanguageServer(target)) return false;
        var known = _serverTarget is { } server && server.BufferId == target.BufferId && server.Project == target.Project;
        return action switch
        {
            "check" => true,
            "definition" => known && _capabilities.Definition,
            "references" => known && _capabilities.References,
            "complete" => known && _capabilities.Completion,
            "hover" => known && _supportsHover,
            "choose" => _resultTarget == target && _resultSource == CurrentEditorText() && _results.Count > 0,
            _ => false
        };
    }

    private bool TryGetCodeToolValue(string path, out object? value)
    {
        value = path switch
        {
            "SplitCode" => _splitCode && CurrentSourceTab() is not null,
            "SplitColumns" => _splitCode && _workbenchWidth >= 940 ? "1fr 1fr" : "1fr",
            "SplitRows" => _splitCode && _workbenchWidth < 940 ? "1fr 1fr" : "1fr",
            "SplitColumn" => _workbenchWidth >= 940 ? 1 : 0,
            "SplitRow" => _workbenchWidth < 940 ? 1 : 0,
            "ToolsOpen" => _toolsOpen,
            "ToolStatus" => _toolStatus,
            "ToolResults" => _resultTarget == CodeTarget() && _resultSource == CurrentEditorText() ? _results.Select(result => new Dictionary<string, object?>
            {
                ["Key"] = result.Key, ["Label"] = result.Label, ["Hint"] = result.Completion?.Detail ?? result.Label
            }).ToArray() : Array.Empty<Dictionary<string, object?>>(),
            "WatchName" => _watch,
            "Watches" => _watches.Select(name => new Dictionary<string, object?>
            {
                ["Key"] = name, ["Label"] = name + " = " + (CurrentPause()?.Variables.FirstOrDefault(v => v.Name == name)?.Value ?? "—")
            }).ToArray(),
            "Breakpoints" => _debug is { Connected: true } session && CodeTarget() == session.Target
                ? string.Join(", ", session.Breakpoints.Select(item => item.Verified
                    ? $"Line {item.BoundLine ?? item.RequestedLine}" : $"Line {item.RequestedLine} (unverified)")) : "",
            "Locals" => CurrentPause() is { } pause ? pause.Frame + "\n" +
                string.Join("\n", pause.Variables.Select(v => $"{v.Scope} · {v.Name} = {v.Value}  {v.Type}")) : "",
            _ when path.StartsWith("OfferTool", StringComparison.Ordinal) => OffersTool(path[9..].ToLowerInvariant()),
            _ => null
        };
        return value is not null;
    }

    private DeveloperDebugPause? CurrentPause() => _debug is { Connected: true } session && session.Target == CodeTarget()
        ? session.Pause : null;

    private int SourceCaret() => (_focusedSource is { IsEffectivelyVisible: true } active
        ? active : FindAuthored("dev-code-editor") as TextBox)?.CaretIndex ?? 0;

    private void RememberCommand(string command)
    {
        if (_manual || string.IsNullOrWhiteSpace(command) || command.Length > 256 ||
            command.Contains('=') || command.Contains('@') ||
            HavenOS.Apps.Dev.Autonomous.DeveloperWorkforceRedaction.ContainsSecret(command) ||
            SensitiveTextRedactor.Redact(command) != command ||
            new[] { "token", "pass", "auth", "key", "secret", "login", "credential" }
                .Any(word => command.Contains(word, StringComparison.OrdinalIgnoreCase))) return;
        if (_terminalHistory.LastOrDefault() != command) _terminalHistory.Add(command);
        if (_terminalHistory.Count > 40) _terminalHistory.RemoveAt(0);
        _historyPosition = _terminalHistory.Count;
    }

    private ValueTask DispatchCodeTool(string action, object? parameter, CancellationToken caller)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!OffersTool(action)) return ValueTask.CompletedTask;
        var generation = _generation;
        var target = CodeTarget();
        if (action == "cancel") { _cancelTool?.Cancel(); return ValueTask.CompletedTask; }
        if (action == "choose")
        {
            if (target is null || parameter is not string key ||
                _results.FirstOrDefault(candidate => candidate.Key == key) is not { } item) return ValueTask.CompletedTask;
            if (item.Path != target.RelativePath)
            {
                if (_queueHavenSourceDocument is not null)
                {
                    _pending = true;
                    return DispatchHavenSourceDocumentAsync(item.Path, generation, caller);
                }
                if (!TrySetValue("SourcePath", item.Path)) return ValueTask.CompletedTask;
                return DispatchAsync("dev.open-source", null, caller);
            }
            if (item.Completion is { } completion)
            {
                if (SourceCaret() != item.Caret) _toolStatus = "The caret moved. Request suggestions again.";
                else
                {
                    try
                    {
                        var text = SourcePage.ApplyCompletionToText(CurrentEditorText(), item.Caret, completion);
                        if (text.Length > DeveloperSourceReviewSession.MaximumTextCharacters || text.Contains('\0')) throw new InvalidOperationException("The edit is too large.");
                        if (TrySetValue("DraftText", text)) _toolStatus = "Suggestion inserted into the draft.";
                    }
                    catch (InvalidOperationException) { _toolStatus = "This suggestion could not be inserted safely."; }
                }
            }
            else if (item.Range is { } range) SelectToolRange(range);
            NotifyWorkspaceBindings();
            return ValueTask.CompletedTask;
        }
        if (action is "panel" or "split" or "watch" or "unwatch" or "previous" or "next")
        {
            switch (action)
            {
                case "panel": _toolsOpen = !_toolsOpen; break;
                case "split": _splitCode = !_splitCode; break;
                case "watch":
                    if (_watch.Trim() is { Length: > 0 and <= 128 } name && _watches.Count < 32)
                    { _watches.Add(name); _watch = ""; }
                    else _toolStatus = "Use a variable name of 1–128 characters. You can watch up to 32 names.";
                    break;
                case "unwatch" when parameter is string watched: _watches.Remove(watched); break;
                case "previous": _command = _terminalHistory[--_historyPosition]; break;
                case "next": _command = ++_historyPosition == _terminalHistory.Count ? "" : _terminalHistory[_historyPosition]; break;
            }
            NotifyWorkspaceBindings();
            return ValueTask.CompletedTask;
        }

        _toolBusy = true;
        _toolsOpen = true;
        _toolStatus = "Waiting for project tools…";
        var caret = SourceCaret();
        var textSnapshot = CurrentEditorText();
        return new(_work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            using var linked = original.CreateOwnedLinkedScope(caller, _businessToken);
            _cancelTool = linked;
            try
            {
                original.DemandPublication();
                NotifyOriginal(original);
                if (action == "close") await CloseDebuggerAsync();
                else if (target is not null && CodeTarget() == target)
                {
                    var position = SourcePage.PositionAt(textSnapshot, caret);
                    if (action is "debug" or "break" or "step" or "continue" or "inspect")
                        await DebugAsync(action, target, position.Line + 1, linked.Token);
                    else await QueryLanguageAsync(action, target, textSnapshot, caret, position, linked.Token);
                }
            }
            catch (OperationCanceledException) { _toolStatus = "The tool request ended before a result was available."; }
            catch (UnauthorizedAccessException) { _toolStatus = "Access to this project tool was denied."; }
            catch (Exception error) when (error is IOException or InvalidOperationException or InvalidDataException or
                NotSupportedException or TimeoutException or System.Text.Json.JsonException or KeyNotFoundException or ArgumentException)
            { _toolStatus = "The tool could not complete the request. Check the project and tool status."; }
            finally
            {
                _cancelTool = null;
                _toolBusy = false;
                if (original.IsPublicationCurrent) NotifyOriginal(original);
            }
        }));
    }

    private void SelectToolRange(CodeRange range)
    {
        try
        {
            var text = CurrentEditorText();
            var start = SourcePage.OffsetAt(text, range.Start);
            var end = SourcePage.OffsetAt(text, range.End);
            _editorTextSelection = CuiTextSelection.ForText(++_editorNavigationRequest, text, start, Math.Max(end - start, 0));
        }
        catch (InvalidOperationException) { _toolStatus = "This location is outside the current draft."; }
    }

    private async Task QueryLanguageAsync(string action, DeveloperToolTarget target, string text, int caret, CodePosition position, CancellationToken caller)
    {
        _results = [];
        _resultSource = null;
        await using var lease = await InvokeOriginalSource(() => _toolOwner!.OpenLanguageAsync(target, caller));
        if (lease.Target != target || !lease.Revocation.CanBeCanceled) throw new UnauthorizedAccessException();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, lease.Revocation);
        linked.CancelAfter(TimeSpan.FromSeconds(20));
        var token = linked.Token;
        token.ThrowIfCancellationRequested();
        if (CodeTarget() != target || !_active) throw new OperationCanceledException();
        var client = lease.Client;
        var uri = lease.DocumentUri;
        await client.OpenDocumentAsync(uri, lease.LanguageId, text, 1, token);
        var advanced = client as IAdvancedLanguageServerClient;
        var output = new List<ToolResult>();
        string? documentation = null;
        static string Key() => Guid.NewGuid().ToString("N");
        if (action == "check")
        {
            var diagnostics = await client.GetDiagnosticsAsync(uri, lease.WorkspaceRoot, TimeSpan.FromSeconds(8), token);
            foreach (var issue in diagnostics.Where(d => d.RelativePath == target.RelativePath).Take(100))
                output.Add(new(Key(), $"{issue.Severity} · {issue.Range.Start.Line + 1} · {issue.Message}", target.RelativePath, issue.Range, caret));
        }
        else if (action == "hover" && lease.SupportsHover)
            documentation = SensitiveTextRedactor.Redact(await lease.HoverAsync(position, token), 8192);
        else if (advanced is not null && action == "complete" && advanced.AdvancedCapabilities.Completion)
        {
            var choices = await advanced.GetCompletionsAsync(uri, position, token);
            foreach (var option in choices.Take(100))
                output.Add(new(Key(), option.Label, target.RelativePath, null, caret, option));
        }
        else if (advanced is not null && action is ("definition" or "references"))
        {
            var locations = action == "definition"
                ? await advanced.GetDefinitionAsync(uri, position, lease.WorkspaceRoot, token)
                : await advanced.FindReferencesAsync(uri, position, lease.WorkspaceRoot, true, token);
            foreach (var location in locations.Where(item => item.IsInWorkspace).Take(100))
            {
                var path = location.DisplayPath;
                if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) || path.Contains(':') ||
                    path.Split('/', '\\').Any(segment => segment is "" or "." or "..") || path.Any(char.IsControl)) continue;
                output.Add(new(Key(), $"{path}:{location.Range.Start.Line + 1}:{location.Range.Start.Character + 1}", path, location.Range, caret));
            }
        }
        else throw new NotSupportedException();
        token.ThrowIfCancellationRequested();
        if (!_active || CodeTarget() != target || text != CurrentEditorText())
        {
            _toolStatus = "The draft changed. Request results again.";
            return;
        }
        _serverTarget = target;
        _capabilities = advanced?.AdvancedCapabilities ?? LanguageServerCapabilities.None;
        _supportsHover = lease.SupportsHover;
        _resultTarget = target;
        _resultSource = text;
        _results = output;
        _toolStatus = action == "hover" ? string.IsNullOrWhiteSpace(documentation) ? "No documentation at this position." : documentation
            : output.Count == 0 ? "No results for this file." : $"Showing {output.Count} results.";
        if (action == "definition" && output.Count == 1 && output[0].Path == target.RelativePath)
            SelectToolRange(output[0].Range!);
    }

    private async Task DebugAsync(string action, DeveloperToolTarget target, int line, CancellationToken token)
    {
        if (action == "debug")
        {
            var lease = await InvokeOriginalSource(() => _toolOwner!.OpenDebuggerAsync(target, token));
            if (lease.Target != target || !lease.Revocation.CanBeCanceled || lease.Revocation.IsCancellationRequested ||
                !_active || CodeTarget() != target || token.IsCancellationRequested)
            {
                await lease.DisposeAsync();
                throw new UnauthorizedAccessException();
            }
            _debug = new DeveloperDebugSession(lease);
            _debug.Stopped += OnDebugChange;
            _debug.Ended += OnDebugChange;
            _toolStatus = "Debugger connected. Select a line to set a breakpoint.";
            return;
        }
        if (_debug is not { Connected: true } session || session.Target != target) throw new InvalidOperationException();
        switch (action)
        {
            case "break":
                await session.ToggleBreakpointAsync(line, token);
                _toolStatus = "Breakpoint list updated.";
                break;
            case "inspect":
                await session.RefreshAsync(token);
                _toolStatus = session.Pause is null ? "No stopped frame." : "Stopped frame and local variables";
                if (session.Pause?.Line is int current && current > 0 && target == CodeTarget())
                {
                    var location = new CodePosition(current - 1, 0);
                    SelectToolRange(new(location, location));
                }
                break;
            case "continue" or "step":
                await session.ResumeAsync(action == "step", token);
                _toolStatus = "Resume request accepted.";
                break;
        }
    }

    private void OnDebugChange(object? sender, EventArgs args) => Dispatcher.UIThread.Post(() =>
    {
        if (!_active || _work.IsRetiring || _debug is not { } session || sender != session) return;
        _toolStatus = session.Connected ? "Paused. Inspect the stopped frame." : "Debug session ended.";
        NotifyWorkspaceBindings();
    });

    private async Task CloseDebuggerAsync()
    {
        if (_debug is not { } session) return;
        session.Stopped -= OnDebugChange;
        session.Ended -= OnDebugChange;
        await session.DisposeAsync();
        _debug = null;
        _watches.Clear();
        _watch = "";
        _toolStatus = "Debug session closed.";
    }
}
