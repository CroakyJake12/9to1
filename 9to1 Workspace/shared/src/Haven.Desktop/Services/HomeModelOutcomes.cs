using System.ComponentModel;
using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using HavenOS.Home;

namespace Haven.Desktop.Services;

/// <summary>One owner per workspace service lifetime. The preference is durable.
/// Overrides belong to a conversation (including any other view of it) or a tab.
/// A change to this state never edits a provider route or an admitted job.</summary>
internal sealed class HomeModelOutcomes
{
    private readonly Dictionary<Guid, ModelOutcome> _tabs = [];
    private readonly Dictionary<Guid, ModelOutcome> _conversations = [];
    private AuthenticatedResourceActor? _actor;
    private HomeModelOutcomePreferences.Snapshot? _saved;

    internal ModelOutcome Default => _saved?.Value.Outcome ?? ModelOutcomeScale.Initial;
    internal bool CanSave => _saved is not null;

    internal async Task RestoreAsync(AuthenticatedResourceActor actor, HomeModelOutcomePreferences store, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_actor != actor)
        {
            _tabs.Clear();
            _conversations.Clear();
            _saved = null;
            _actor = actor;
        }
        var previous = _saved;
        try
        {
            var saved = await store.ReadAsync(token);
            if (_actor == actor && ReferenceEquals(previous, _saved)) _saved = saved;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Keep an unreadable or temporarily unavailable record intact. The
            // picker can still set a session override and retry on the next open.
            System.Diagnostics.Trace.TraceWarning("Default effort read failed ({0}).", error.GetType().Name);
        }
    }

    internal bool Current(AuthenticatedResourceActor actor) => actor == _actor;

    internal ModelOutcome? Read(AuthenticatedResourceActor actor, Guid tab, Guid? conversation)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!Current(actor)) return null;
        if (conversation is { } id && _conversations.TryGetValue(id, out var shared)) return shared;
        return _tabs.GetValueOrDefault(tab, Default);
    }

    internal void Choose(AuthenticatedResourceActor actor, Guid tab, Guid? conversation, ModelOutcome? value)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!Current(actor)) return;
        if (conversation is { } id)
        {
            if (value is { } selection) _conversations[id] = selection;
            else _conversations.Remove(id);
            // Consume any choice made on this tab before the conversation opened.
            _tabs.Remove(tab);
        }
        else if (value is { } selection) _tabs[tab] = selection;
        else _tabs.Remove(tab);
    }

    internal void Bind(AuthenticatedResourceActor actor, Guid tab, Guid conversation)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (Current(actor) && _tabs.Remove(tab, out var selection))
            _conversations.TryAdd(conversation, selection);
    }

    internal async Task<bool> SaveAsync(AuthenticatedResourceActor actor, HomeModelOutcomePreferences store,
        ModelOutcome value, Func<CancellationToken, Task<bool>> ensureStore, CancellationToken token)
    {
        var before = _saved;
        if (before is null || !Current(actor) || !store.CanEdit) return false;
        if (before.Serialized is null && !await ensureStore(token))
            throw new UnauthorizedAccessException("The profile cannot save preferences.");
        if (!Current(actor) || !ReferenceEquals(before, _saved)) return false;
        var result = await store.SaveAsync(before, before.Value with { Outcome = value }, token);
        if (!Current(actor)) return false;
        if (ReferenceEquals(before, _saved)) _saved = result.Current;
        return result.Saved;
    }
}

internal sealed class HomeOutcomePicker(HomeModelOutcomes outcomes, HomeModelOutcomePreferences store,
    HomeModelPickerCuiSurface surface, AuthenticatedResourceActor actor, Guid tab, Guid? conversation,
    Func<bool> current, Func<CancellationToken, Task<bool>> ensureStore) : INotifyPropertyChanged
{
    private ModelOutcome _value = outcomes.Read(actor, tab, conversation) ?? ModelOutcomeScale.Initial;
    private bool _saving;
    private string? _notice;
    public event PropertyChangedEventHandler? PropertyChanged;

    internal bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "ShowOutcome" => surface.CompactRole == "chat",
            "ShowProviderReasoning" => surface.CompactRole != "chat",
            "CompactEffectiveReasoning" when surface.CompactRole == "chat" => DescribeLevel(),
            "OutcomeStep" => (double)_value,
            "OutcomeName" => _value.Label(),
            "OutcomeMark" => _value.Mark(),
            "OutcomeDescription" => _value == ModelOutcome.AutonomousWork
                ? "Continues until done, blocked or stopped. Permissions still apply."
                : _value.StartsTask() ? "Starts a task with your current permissions."
                : conversation is null ? "Applies to new replies in this tab." : "Applies to the next reply in this conversation.",
            "OutcomeEffort" => DescribeLevel(),
            "OutcomeScope" => _notice ?? (conversation is null ? "This tab" : "This conversation"),
            "CanSaveOutcome" => !_saving && outcomes.CanSave && store.CanEdit && _value != outcomes.Default,
            "OutcomeSaveLabel" => _saving ? "Saving…" : !outcomes.CanSave || !store.CanEdit ? "Session only" :
                _value == outcomes.Default ? "Default" : "Make default",
            "ShowOutcomeReset" => _value != outcomes.Default,
            "OutcomeResetHint" => "Use default · " + outcomes.Default.Label(),
            "HasCompactReasoningControl" when surface.CompactRole == "chat" => false,
            _ => null
        };
        return value is not null;
    }

    private string DescribeLevel()
    {
        if (!surface.HasSessionSelection && string.IsNullOrWhiteSpace(surface.EffectiveModelId))
            return "Choose a model";
        var levels = surface.EffectiveAdvertisedReasoningIds;
        if (levels.Count <= 1) return _value == ModelOutcome.AutonomousWork ? "9to1 · Ongoing review"
            : _value.SoftwareReviewPasses() switch
            {
                1 => "9to1 · 1 review pass",
                2 => "9to1 · 2 review passes",
                _ => "9to1 · Single pass"
            };
        if (levels is ["disabled", "enabled"])
            return _value.AdvertisedOrdinal(levels.Count) == 1 ? "Model thinking · On" : "Model thinking · Off";
        return _value.AdvertisedOrdinal(levels.Count) is { } index
            ? "Effort · " + levels[index] : "Effort unavailable";
    }

    internal bool Set(double step)
    {
        if (!current() || surface.CompactRole != "chat" ||
            !ModelOutcomeScale.TryReadStop(step, out var value)) return false;
        if (value == _value) return true;
        outcomes.Choose(actor, tab, conversation, value);
        _value = value;
        _notice = null;
        Notify();
        return true;
    }

    internal void Reset()
    {
        if (!current()) return;
        outcomes.Choose(actor, tab, conversation, null);
        _value = outcomes.Default;
        _notice = null;
        Notify();
    }

    internal async Task SaveAsync(CancellationToken token)
    {
        if (!current() || _saving || _value == outcomes.Default) return;
        var requested = _value;
        _saving = true;
        Notify();
        try
        {
            var saved = await outcomes.SaveAsync(actor, store, requested, ensureStore, token);
            if (!current()) return;
            _notice = saved ? "Default saved" : "Default changed elsewhere";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceWarning("Default effort write failed ({0}).", error.GetType().Name);
            _notice = "Couldn’t save default";
        }
        finally
        {
            _saving = false;
            if (current()) Notify();
        }
    }

    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}
