using Haven.Desktop.Views.Pages.Chat;
using NineToOne.Cui.AI;

namespace Haven.Desktop.Services;

internal sealed class EditorAssistantComposer(FloatingAiBarState state, DeveloperWorkforceSession session,
    Func<object?> identity, Func<bool> unavailable, Func<bool> validate, Action cleared,
    CancellationToken lifetime, string subject)
    : IChatComposerSource
{
    private DeveloperWorkforceSession? Team => session.Active ? session : null;
    public object? ActionIdentity => (Team?.Version, identity(), state.ModelSelection, state.AccessMode);
    public string Draft
    {
        get => state.Prompt;
        set
        {
            if (IsSafetyLocked || Team?.Locked == true || state.Prompt == value) return;
            if (value.Length == 0) cleared();
            state.Prompt = value;
        }
    }
    public string Placeholder => Team?.QuickEdit == true ? "Describe a change to this " + subject : Team != null ? "Describe the work for your team" : HasModel ? "Ask about this project" : "Choose a model first";
    private bool HasModel => state.ModelSelection is { } selected &&
        state.Models.Any(item => item.IsAvailable && item.Id == selected.ModelId);
    public bool IsSending => Team?.Busy == true || state.RequestState is AppAiRequestState.CapturingContext or AppAiRequestState.Generating
        or AppAiRequestState.WaitingForApproval or AppAiRequestState.ExecutingAction;
    public bool IsSafetyLocked => lifetime.IsCancellationRequested || unavailable();
    public bool CanSend => !IsSafetyLocked && !IsSending && (Team?.CanReview ?? HasModel) && !string.IsNullOrWhiteSpace(Draft);
    public bool HasAdd => false;
    public bool HasSettings => false;
    public bool HasFormatting => false;
    public bool HasQueueAction => false;
    public bool IsEditing => false;
    public IReadOnlyList<ChatComposerChip> Chips => [];
    public async ValueTask Send()
    {
        if (!CanSend || !validate()) return;
        if (Team is { } team)
        {
            await team.DispatchAsync("TeamReview", null, lifetime);
            return;
        }
        var snapshot = Draft;
        await state.SubmitAsync(lifetime);
        if (!IsSafetyLocked && state.RequestState == AppAiRequestState.Completed && Draft == snapshot &&
            state.Turns.LastOrDefault()?.Prompt == snapshot) Draft = "";
    }
    public ValueTask Stop() { if (Team is { } team) team.Stop(); else state.Cancel(); return ValueTask.CompletedTask; }
    public ValueTask Add() => ValueTask.CompletedTask;
    public ValueTask OpenSettings() => ValueTask.CompletedTask;
    public ValueTask CloseSettings() => ValueTask.CompletedTask;
    public ValueTask SetActionMode(string mode) => ValueTask.CompletedTask;
    public ValueTask SetResponseMode(string mode) => ValueTask.CompletedTask;
    public ValueTask InvokeChip(string id) => ValueTask.CompletedTask;
    public ValueTask RemoveChip(string id) => ValueTask.CompletedTask;
    public ValueTask FormatSelection(string command) => ValueTask.CompletedTask;
    public ValueTask InsertEmoji(string emoji) => ValueTask.CompletedTask;
    public ValueTask CancelEdit() => ValueTask.CompletedTask;
}
