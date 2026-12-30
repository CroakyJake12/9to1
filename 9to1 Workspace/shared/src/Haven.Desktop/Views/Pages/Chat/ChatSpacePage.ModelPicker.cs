using Avalonia.Threading;
using Haven.Application.Haven;
using Haven.Core;
using HavenOS.Apps.Spaces.Chat;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class ChatSpacePage
{
    // Only the current composer can be a destination. No draft text, messages,
    // credentials or participant definitions are retained by the picker.
    internal sealed record ModelPickerTarget(ChatSpaceController.NavigationReceipt Navigation,
        int Revision, long Generation, long RosterLoad, ChatConversationMode Mode, bool Dirty,
        Guid? TeamId, long? TeamRevision, ChatSpaceModelChoice? Model, bool SafetyLocked);

    internal ModelPickerTarget? ObserveHostedModel()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_hostedNavigation is not { IsCurrent: true } hosted || _savingCoordination) return null;
        var state = _controller.State;
        var navigation = hosted.Observe();
        if (state.IsLoading || !ReferenceEquals(state, _controller.State) ||
            navigation.ConversationId != state.Conversation?.Id ||
            navigation.BranchId != state.Conversation?.CurrentBranchId) return null;
        var index = state.Composer.SelectedModelIndex;
        var selected = index >= 0 && index < state.Models.Count ? state.Models[index] : null;
        if (selected?.Name != state.Composer.SelectedModelName) return null;
        return new(navigation, state.Revision, _generation, Interlocked.Read(ref _rosterLoadVersion),
            _mode, _draftDirty, _coordination?.Roster?.TeamId, _coordination?.Roster?.Revision, selected, state.IsSafetyLocked);
    }

    internal (bool Live, global::Haven.Application.ChatContextUsage? Usage) ObservePickerUsage(ModelPickerTarget expected)
    {
        if (expected.SafetyLocked || ObserveHostedModel() != expected || expected.Model is not { } model ||
            _controller.State.Conversation is not { } displayed) return default;
        var latest = displayed.Messages.LastOrDefault(row => row.Role == MessageRole.Assistant && row.ModelName == model.Name);
        return (latest?.IsStreaming == true, latest?.Progress.Usage);
    }

    internal static bool MatchesPickerModel(ChatSpaceModelChoice model, HavenModelProjectionSnapshot route) =>
        model.ProviderIdentity is { } identity && identity.ProviderId == route.ProviderId &&
        identity.ModelId == route.ModelId && (!route.LocalityKnown || identity.IsLocal == route.IsLocal) &&
        model.Name == NewChatPage.HomeRequestName(route);

    internal void ApplyHostedDefault(ModelPickerTarget original, ModelProviderIdentity identity)
    {
        if (original.SafetyLocked || ObserveHostedModel() != original ||
            _controller.State.Composer.IsModelSelectionExplicit || original.Model?.ProviderIdentity == identity) return;
        var key = ProviderModelDescriptor.RequestNameFor(identity.ProviderId, identity.ModelId);
        var matches = _controller.State.Models.Where(item => item.ProviderIdentity == identity && item.Name == key)
            .Take(2).ToArray();
        InvokeOriginalSource(() => _controller.TryApplyHomeDefault(original.Navigation, original.Revision,
            matches.Length == 1 ? matches[0] : null));
    }

    internal bool ApplyHostedModel(ModelPickerTarget original, HavenModelProjectionSnapshot? route)
    {
        if (ObserveHostedModel() != original || original.SafetyLocked) return false;
        ChatSpaceModelChoice? selection = null;
        if (route is not null)
        {
            var matches = _controller.State.Models.Where(item => MatchesPickerModel(item, route)).Take(2).ToArray();
            if (matches.Length == 1) selection = matches[0];
        }
        // An unavailable or cleared Home route cannot send via the previous
        // selection. The controller repeats ownership checks under its gate.
        return InvokeOriginalSource(() => _controller.TryApplyModelSelection(original.Navigation, original.Revision, selection));
    }
}
