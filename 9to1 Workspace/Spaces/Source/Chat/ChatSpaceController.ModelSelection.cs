using Haven.Core;

namespace HavenOS.Apps.Spaces.Chat;

public sealed partial class ChatSpaceController
{
    // Request names are provider keys, not labels. Do not silently dispatch to a
    // differently cased entry or take the first of two identical request names.
    private static int UniqueModelIndex(IReadOnlyList<ModelDescriptor> inventory, string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return -1;
        var found = -1;
        for (var i = 0; i < inventory.Count; i++)
        {
            if (inventory[i].Name != name) continue;
            if (found >= 0) return -1;
            found = i;
        }
        return found;
    }

    private ModelDescriptor? SelectedModel(ChatSpaceComposer composer)
    {
        var index = composer.SelectedModelIndex;
        return index >= 0 && index < _modelDescriptors.Count && _modelDescriptors[index].Name == composer.SelectedModelName
            ? _modelDescriptors[index] : null;
    }

    /// <summary>Observe the existing model for this exact Options page.
    /// No discovery, fallback, state change or provider request.</summary>
    public ModelDescriptor? ObserveToolModel(ChatBranchOptions target)
    {
        lock (_gate)
            return !_state.IsSafetyLocked && !_state.IsLoading && !_state.Composer.IsSending &&
                ReferenceEquals(_state.ThreadSettings?.Original, target)
                ? SelectedModel(_state.Composer) : null;
    }

    private static string? ResolveSelectedModel(string? explicitSelection, ChatSpaceModelInventory inventory)
    {
        var requested = explicitSelection ?? inventory.PreferredModelName;
        if (string.IsNullOrWhiteSpace(requested) && !inventory.PreventImplicitFallback)
            requested = Haven.Application.ChatModelInventoryCache.Select(inventory.Models, null, null)?.Name;
        var index = UniqueModelIndex(inventory.Models, requested);
        return index < 0 ? null : inventory.Models[index].Name;
    }

    public void SelectModel(string modelName) => Change(state =>
    {
        var index = UniqueModelIndex(_modelDescriptors, modelName);
        if (index < 0) throw new ArgumentException("Choose a unique model in the current governed inventory.", nameof(modelName));
        return WithSelection(state, index);
    });

    // The host resolves the Home route against the exact displayed inventory.
    // Even a selection of the same name creates a new state, invalidating a
    // picker opened before the change. A missing route clears the previous
    // destination, never the draft, running turn, roster or saved profile.
    public bool TryApplyModelSelection(NavigationReceipt navigation, int revision,
        ChatSpaceModelChoice? selection) => ApplyModelSelection(navigation, revision, selection, inherited: false);

    public bool TryApplyHomeDefault(NavigationReceipt navigation, int revision,
        ChatSpaceModelChoice? selection) => ApplyModelSelection(navigation, revision, selection, inherited: true);

    private bool ApplyModelSelection(NavigationReceipt navigation, int revision,
        ChatSpaceModelChoice? selection, bool inherited)
    {
        ChatSpaceViewState next;
        lock (_gate)
        {
            var observed = _state;
            if (observed.Revision != revision || navigation != ObserveNavigation() ||
                observed.IsLoading || observed.IsSafetyLocked || _composerCreation is not null ||
                inherited && (observed.Composer.IsModelSelectionExplicit || observed.Composer.IsSending)) return false;
            var index = UniqueModelIndex(_modelDescriptors, selection?.Name);
            if (selection is not null && (index < 0 || index >= observed.Models.Count ||
                !ReferenceEquals(observed.Models[index], selection) ||
                _modelDescriptors[index].ProviderIdentity != selection.ProviderIdentity)) return false;
            if (inherited && observed.Composer.SelectedModelIndex == index) return false;
            next = WithSelection(observed, index, inherited) with { Revision = observed.Revision + 1 };
            Volatile.Write(ref _state, next);
        }
        StateChanged?.Invoke(next);
        return true;
    }

    private ChatSpaceViewState WithSelection(ChatSpaceViewState state, int index, bool inherited = false)
    {
        var selected = index < 0 ? null : _modelDescriptors[index];
        return state with
        {
            Composer = state.Composer with { SelectedModelName = selected?.Name,
                SelectedModelIndex = index, IsModelSelectionExplicit = selected is not null && !inherited },
            Status = inherited && selected is not null || state.Composer.IsSending ||
                state.PermissionCard is not null || state.Status.Tone == ChatSpaceStatusTone.Error
                ? state.Status : selected is null
                    ? new("Choose an available model for this Space.", ChatSpaceStatusTone.Neutral, true)
                    : new($"Chat model set to {selected.Label}.", ChatSpaceStatusTone.Success, true)
        };
    }
}
