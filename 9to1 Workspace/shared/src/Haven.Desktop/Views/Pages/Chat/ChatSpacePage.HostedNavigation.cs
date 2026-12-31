using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using HavenOS.Apps.Spaces.Chat;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class ChatSpacePage
{
    private HostedNavigation? _hostedNavigation;
    private ChatSpaceController.NavigationReceipt? _lastHostedReceipt;
    private IReadOnlyList<ChatSpaceRecentChat>? _lastHostedRows;

    /// <summary>Navigation-only capability retained by the actual outer Spaces host.
    /// The shared composer and the conversation operations remain on this page/controller.
    /// It cannot be reconstructed from a CUI command string or a conversation GUID.</summary>
    internal sealed class HostedNavigation
    {
        private readonly ChatSpacePage owner;
        internal HostedNavigation(ChatSpacePage owner) => this.owner = owner;
        internal event Action<HostedNavigation>? Changed;
        internal ChatSpaceController.NavigationReceipt Observe() => owner._controller.ObserveNavigation();
        internal bool IsCurrent => owner.IsHostedNavigationCurrent(this);
        internal bool IsLoading => owner._controller.State.IsLoading;
        internal bool HasConversationWork(Guid id) => owner._controller.HasConversationWork(id);
        internal bool HasUnboundDraft => owner._controller.State is { Conversation: null } state &&
            (!string.IsNullOrWhiteSpace(state.Composer.Draft) || state.Composer.Attachments.Count > 0);
        internal bool HasUnboundAttachments => owner._controller.State is { Conversation: null, Composer.Attachments.Count: > 0 };
        internal void Notify() => Changed?.Invoke(this);

        internal bool DepartureStillCurrent(ChatSpaceViewState? prepared) =>
            prepared is not null && IsCurrent && ReferenceEquals(prepared, owner._controller.State) &&
            !owner._savingCoordination && !owner._draftDirty && !owner.EditingRosterEntry &&
            !prepared.Composer.IsSending && !prepared.IsLoading;

        private void DemandSettledMembers()
        {
            Dispatcher.UIThread.VerifyAccess();
            if (owner._savingCoordination)
                throw new InvalidOperationException("Wait for the changes to finish saving.");
            if (!owner._draftDirty && !owner.EditingRosterEntry) return;
            owner._rosterOpen = true;
            owner._modeNotice = owner.EditingRosterEntry ? "Finish editing or cancel before leaving this chat."
                : "Save or discard your member changes before leaving this chat.";
            owner._bindings.Refresh();
            throw new InvalidOperationException(owner._modeNotice);
        }

        internal void ClearUnboundDraftIfMatches(string expectedDraft)
        {
            if (owner._controller.State is { Conversation: null, Composer.Attachments.Count: 0 } state &&
                string.Equals(state.Composer.Draft, expectedDraft, StringComparison.Ordinal))
                owner._controller.UpdateDraft(string.Empty);
        }

        internal async Task<IReadOnlyList<Conversation>> ReadRecentAsync(CancellationToken token)
        {
            IReadOnlyList<Conversation>? result = null;
            await owner.RunHostedNavigationAsync(this, async (original, linked) =>
            {
                result = await original.AwaitAsync(owner._controller.ReadNavigationRecentAsync(linked)).ConfigureAwait(false);
                original.DemandPublication();
            }, token).ConfigureAwait(false);
            return result ?? throw new InvalidOperationException("The current Team history was not available.");
        }

        internal async Task<ChatSpaceController.NavigationReceipt> NavigateAsync(Guid? conversationId, bool create,
            ChatSpaceController.NavigationReceipt expected, Func<CancellationToken, Task> admit, CancellationToken token)
        {
            DemandSettledMembers();
            ChatSpaceController.NavigationOutcome? result = null;
            await owner.RunHostedNavigationAsync(this, async (original, linked) =>
            {
                async Task AdmitCurrent(CancellationToken scope)
                {
                    original.DemandPublication();
                    await admit(scope).ConfigureAwait(false);
                    original.DemandPublication();
                }
                result = await original.AwaitAsync(owner._controller.NavigateHostedAsync(
                    conversationId, create, expected, AdmitCurrent, linked)).ConfigureAwait(false);
                original.DemandPublication();
            }, token).ConfigureAwait(false);
            return result?.Receipt ?? throw new InvalidOperationException(result?.Refusal ?? "The Team conversation did not open.");
        }

        internal async Task<ChatSpaceController.NavigationReceipt> ClearToEmptyAsync(
            ChatSpaceController.NavigationReceipt expected, Func<CancellationToken, Task> admit, CancellationToken token)
        {
            DemandSettledMembers();
            ChatSpaceController.NavigationOutcome? result = null;
            await owner.RunHostedNavigationAsync(this, async (original, linked) =>
            {
                async Task AdmitCurrent(CancellationToken scope)
                {
                    original.DemandPublication();
                    await admit(scope).ConfigureAwait(false);
                    original.DemandPublication();
                }
                result = await original.AwaitAsync(owner._controller.ClearToEmptyHostedAsync(
                    expected, AdmitCurrent, linked)).ConfigureAwait(false);
                original.DemandPublication();
            }, token).ConfigureAwait(false);
            return result?.Receipt ?? throw new InvalidOperationException(result?.Refusal ?? "The Team chat could not be cleared.");
        }

        internal async Task PrepareDepartureAsync(CancellationToken token, bool allowUnboundDraft = false)
        {
            await owner.DemandHostedActionsSettledAsync(this, token).ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(DemandSettledMembers).GetTask().ConfigureAwait(false);
            var before = owner._controller.State;
            var navigation = Observe();
            if (before.IsLoading) throw new InvalidOperationException("Wait for Team chat to finish opening.");
            if (HasUnboundAttachments || (!allowUnboundDraft && HasUnboundDraft))
                throw new InvalidOperationException("Start a Team chat or clear the unsent draft before leaving this view.");
            ConversationDraftConflictException? refusal = null;
            await owner.RunHostedNavigationAsync(this, async (original, linked) =>
            {
                refusal = await original.AwaitAsync(owner._controller.TrySaveDraftForDepartureAsync(linked)).ConfigureAwait(false);
                original.DemandPublication();
            }, token).ConfigureAwait(false);
            // The original hosted operation settled an expected local CAS refusal,
            // not an actual I/O/authority/lifecycle failure. Refuse the external
            // departure before its irreversible seal without poisoning that owner.
            if (refusal is not null) throw refusal;
            await owner.DemandHostedActionsSettledAsync(this, token).ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(DemandSettledMembers).GetTask().ConfigureAwait(false);
            if (Observe() != navigation || owner._controller.State.Composer != before.Composer)
                throw new InvalidOperationException("The Team draft changed during save. Try again.");
        }
    }

    internal HostedNavigation BindHostedNavigation()
    {
        Dispatcher.UIThread.VerifyAccess();
        lock (_gate)
        {
            if (_active || _initialized || _hostedNavigation is not null)
                throw new InvalidOperationException("Bind the original outer navigation before activating Team chat.");
            _hostedNavigation = new(this);
            _bindings.UseHostedNavigation();
            return _hostedNavigation;
        }
    }

    private bool IsHostedNavigationCurrent(HostedNavigation navigation)
    { lock (_gate) return ReferenceEquals(_hostedNavigation, navigation) && IsCurrent(_generation); }

    private bool HostedMutationAvailable()
    { lock (_gate) return _hostedNavigation is null || IsCurrent(_generation); }

    // The outer Spaces command is distinct from these two loader action owners.
    // A queued action accepted before detach must not revive on reactivation.
    // Refuse rather than wait for an active response/action or discard a fault.
    private async Task DemandHostedActionsSettledAsync(HostedNavigation navigation, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var actions = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!IsHostedNavigationCurrent(navigation) ||
                _hostedOriginalShow is not { IsCompletedSuccessfully: true } show ||
                show.Result.State != CakeOS.Cui.Runtime.CuiSceneAvailabilityState.Ready)
                throw new InvalidOperationException("The original Team chat scene is unavailable.");
            return new[] { _host.CaptureOriginalActionSettlement(show), _composerView.CaptureOriginalActionSettlement(),
                _permissionCard.CaptureOriginalActionSettlement() };
        }).GetTask().ConfigureAwait(false);
        if (actions.Any(action => !action.IsCompleted))
            throw new InvalidOperationException("Wait for the current Team chat action to finish before leaving.");
        await Task.WhenAll(actions).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
    }

    private Task RunHostedNavigationAsync(HostedNavigation navigation,
        Func<DesktopOriginalWorkLifetime.Original, CancellationToken, Task> body, CancellationToken token)
    {
        long generation;
        lock (_gate)
        {
            generation = _generation;
            if (!IsHostedNavigationCurrent(navigation)) throw new InvalidOperationException("The original hosted Team view is no longer current.");
        }
        return _work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation) && ReferenceEquals(_hostedNavigation, navigation));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, original.Token);
            original.DemandPublication();
            await body(original, linked.Token).ConfigureAwait(false);
        });
    }

    private void RefreshCurrentNavigation()
    {
        Dispatcher.UIThread.VerifyAccess();
        var state = _controller.State;
        if (state.IsLoading || state.Status.Tone == ChatSpaceStatusTone.Error)
        {
            _teamEditor?.SetConversationId(null);
            return;
        }
        _teamEditor?.SetConversationId(state.Conversation?.Id);
        if (_hostedNavigation is not { } navigation || !navigation.IsCurrent) return;
        var receipt = navigation.Observe();
        if (_lastHostedReceipt == receipt && ReferenceEquals(_lastHostedRows, state.RecentChats)) return;
        _lastHostedReceipt = receipt;
        _lastHostedRows = state.RecentChats;
        navigation.Notify();
    }
}
