using Avalonia.Controls;
using Avalonia.Threading;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeSettingsDestinationPage
{
    internal OriginalSpaceRequestPolicySource? MemoryOwner { get; init; }
    private readonly TextBox _memoryEditor;
    private ChatMemoryView? _memoryView;
    private ChatMemoryRow? _editingMemory;
    private bool _confirmForget, _readingMemory, _memoryRequested;
    private string _memoryStatus = "", _memorySearch = "";

    private void RegisterMemorySearch()
    {
        _bindings.Set("MemorySearch", "");
        _bindings.OnInput("MemorySearch", value =>
        {
            if (!MemoryPage || value is not string query || _memorySearch == query) return;
            _memorySearch = query;
            _bindings.Set("MemorySearch", query);
            PublishMemoryRows();
        });
    }

    private void PublishMemoryRows()
    {
        var query = _memorySearch.Trim();
        var rows = _memoryView?.Rows.Where(row =>
            row.Fact.Text.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
            Source(row).Contains(query, StringComparison.CurrentCultureIgnoreCase))
            .Select(row => new Dictionary<string, object?>
            {
                ["Key"] = RowKey(row), ["Text"] = row.Fact.Text, ["Detail"] = Source(row)
            }).ToArray() ?? [];
        _bindings.Set("MemoryRows", rows);
        _bindings.Set("MemoryHasEntries", _memoryView?.Rows.Count > 0);
        _bindings.Set("MemoryNoResults", query.Length != 0 && _memoryView?.Rows.Count > 0 && rows.Length == 0);
    }
    private bool MemoryPage => _category == "ai-personalisation" && MemoryOwner is not null;

    private void LeaveChatMemory()
    {
        _memoryRequested = _confirmForget = false;
        _editingMemory = null;
        _memoryView = null;
        _memoryEditor.Text = _memoryStatus = _memorySearch = "";
        _bindings.Set("MemorySearch", "");
        _bindings.Set("MemoryRows", Array.Empty<object>());
        _bindings.Set("MemoryOrigin", "");
    }

    private bool MemoryAvailable(string command) => MemoryPage && !_readingMemory && !_work.IsRetiring && !_unavailable &&
        command switch
        {
            "Memory.Refresh" => _editingMemory is null,
            "Memory.Toggle" or "Memory.Open" => _memoryView != null && _editingMemory is null,
            "Memory.Frequency" => _memoryView?.Choices.Enabled == true && _editingMemory is null,
            "Memory.Save" => _editingMemory != null && !_confirmForget,
            "Memory.Cancel" or "Memory.Forget" => _editingMemory != null,
            _ => false
        };

    private void PublishChatMemory()
    {
        _bindings.Set("MemoryVisible", MemoryPage);
        if (!MemoryPage) return;
        if (_active && _additionalCategory == _category && !_memoryRequested && !_work.IsRetiring && !_readingMemory)
        {
            _memoryRequested = true;
            Dispatcher.UIThread.Post(() =>
            {
                if (MemoryPage && _active && _memoryRequested && !_readingMemory && !_work.IsRetiring && _memoryView is null)
                    _ = ChangeMemoryAsync("Memory.Refresh", null, default);
            }, DispatcherPriority.Background);
        }
        var enabled = _memoryView?.Choices.Enabled == true;
        var frequency = _memoryView?.Choices.Frequency;
        var editing = _editingMemory != null;
        var message = _memoryView is null && _memoryStatus.Length == 0 ? "Checking local memory…" : _memoryStatus;
        if (_memoryView?.Rows.Count == 0 && message.Length == 0)
            message = enabled ? "No details saved yet." : "Off. Your local model can remember preferences once you turn this on.";
        _bindings.Set("MemoryReady", !_readingMemory);
        _bindings.Set("MemoryEnabled", enabled);
        _bindings.Set("MemoryHint", frequency switch
        {
            RememberFrequency.Never => "Use existing memories without adding new ones.",
            RememberFrequency.Often => "Consider preferences, studies and recurring interests.",
            RememberFrequency.Always => "Consider every eligible detail. The model can still skip it.",
            _ => "Focus on clear preferences and favourite things."
        });
        HomeSettingsInputs.SetChoices(_bindings, "MemoryFrequencies", Enum.GetValues<RememberFrequency>().Select(f =>
            new Dictionary<string, object?> { ["Name"] = f.ToString(), ["Selected"] = frequency == f }).ToArray(), selected: "Selected");
        _bindings.Set("MemoryHasStatus", message.Length != 0);
        _bindings.Set("MemoryCanToggle", !editing && _memoryView is not null && !_readingMemory);
        _bindings.Set("MemoryStatus", message);
        _bindings.Set("MemoryEditing", editing);
        _bindings.Set("MemoryOrigin", _editingMemory is null ? "" : Source(_editingMemory));
        _bindings.Set("MemoryListVisible", !editing);
        _bindings.Set("MemoryConfirming", _confirmForget);
        _bindings.Set("MemoryEditActions", editing && !_confirmForget);
        _bindings.Set("MemoryForgetLabel", _confirmForget ? "Yes, forget" : "Forget");
        _memoryEditor.IsReadOnly = _confirmForget;
        PublishMemoryRows();
    }

    private static string RowKey(ChatMemoryRow row) => row.Reference.Id + "-" + row.Reference.Revision;
    private static string Source(ChatMemoryRow row) =>
        $"{row.Fact.Topic} · {row.Source} · Revision {row.Reference.Revision}" + (row.Corrected ? " · Corrected" : "");

    private void UpdateMemoryPanel()
    {
        PublishChatMemory();
        _loader.RefreshBindings();
    }

    private Task ChangeMemoryAsync(string command, object? parameter, CancellationToken caller)
    {
        if (!_active || !MemoryAvailable(command) || MemoryOwner is not { } owner) return Task.CompletedTask;
        var generation = _generation;
        _memoryStatus = "";
        ChatMemoryChange? change = null;
        if (_memoryView is { } view)
        {
            switch (command)
            {
                case "Memory.Open":
                    if (parameter is not string key || view.Rows.FirstOrDefault(r => RowKey(r) == key) is not { } entry)
                        return Task.CompletedTask;
                    _editingMemory = entry;
                    _memoryEditor.Text = entry.Fact.Text;
                    UpdateMemoryPanel();
                    _memoryEditor.Focus();
                    return Task.CompletedTask;
                case "Memory.Cancel":
                    if (!_confirmForget) { _editingMemory = null; _memoryEditor.Text = ""; }
                    _confirmForget = false;
                    UpdateMemoryPanel();
                    return Task.CompletedTask;
                case "Memory.Toggle":
                    change = new(view, view.Choices with { Enabled = !view.Choices.Enabled });
                    break;
                case "Memory.Frequency" when parameter is string choice:
                    if (!Enum.TryParse<RememberFrequency>(choice, out var value) || !Enum.IsDefined(value)) return Task.CompletedTask;
                    change = new(view, view.Choices with { Frequency = value });
                    break;
                case "Memory.Forget" when _editingMemory != null:
                    if (!_confirmForget) { _confirmForget = true; UpdateMemoryPanel(); return Task.CompletedTask; }
                    change = new(view, Entry: _editingMemory.Reference);
                    break;
                case "Memory.Save" when _editingMemory != null:
                    var updated = _memoryEditor.Text?.Trim() ?? "";
                    if (!ChatMemoryText.Safe(updated))
                    {
                        _memoryStatus = "Use a short preference without sensitive details, links or numbers.";
                        UpdateMemoryPanel();
                        return Task.CompletedTask;
                    }
                    change = new(view, Entry: _editingMemory.Reference, Correction: updated);
                    break;
            }
        }

        return _work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => _active && IsAlive && MemoryPage && generation == _generation);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(original.Token, caller);
            var token = linked.Token;
            _readingMemory = true;
            try
            {
                UpdateMemoryPanel();
                if (!await original.AwaitAsync(IsAdmittedAsync(token)) || !original.IsAcceptedPublicationCurrent) return;
                var result = await original.AwaitAsync(owner.ManageMemoryAsync(change, original.RunAcceptedSourceCallback, token));
                if (!original.IsAcceptedPublicationCurrent || !await original.AwaitAsync(IsAdmittedAsync(token)) ||
                    !original.IsAcceptedPublicationCurrent) return;
                _memoryView = result;
                _editingMemory = null;
                _confirmForget = false;
                _memoryEditor.Text = "";
                _memoryStatus = command switch
                {
                    "Memory.Save" => "Correction saved.",
                    "Memory.Forget" => "Memory forgotten.",
                    "Memory.Toggle" when !result.Choices.Enabled => "Off. Existing memories are kept until you forget them.",
                    _ => ""
                };
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                if (original.IsAcceptedPublicationCurrent)
                    _memoryStatus = "Memory could not be updated. Refresh and check this device’s local profile.";
            }
            finally
            {
                _readingMemory = false;
                if (original.IsAcceptedPublicationCurrent) UpdateMemoryPanel();
                else if (_active && IsAlive && MemoryPage && !_work.IsRetiring) { _memoryRequested = false; UpdateMemoryPanel(); }
            }
        });
    }
}
