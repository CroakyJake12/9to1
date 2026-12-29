using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Mesh;

public sealed partial class MeshPage
{
    private Dictionary<MeshSyncScope, bool> SyncChanges() => _openingSync
        .Where(item => item.Enabled != (_dialog.Get("Sync" + item.Scope) is true))
        .ToDictionary(item => item.Scope, item => _dialog.Get("Sync" + item.Scope) is true);

    private MeshSyncSelection? SelectedSyncItem() =>
        _dialog.Get("SyncIndex") is int index && index >= 0 && index < _syncChoices.Count ? _syncChoices[index] : null;

    private void ClearSyncChoice()
    {
        _syncChoices = [];
        _dialog.Set("SyncLabels", Array.Empty<string>());
        _dialog.Set("SyncIndex", -1);
        _dialog.Set("ReviewSync", false);
        _dialog.Set("SyncChosen", false);
        _dialog.Set("SyncReview", "");
    }

    private async Task ChooseSyncAsync(MeshPeerRecord peer, MeshSyncScope scope, CancellationToken token)
    {
        ClearSyncChoice();
        if (_confirm || _editing || _dialog.Get("Choose" + scope) is not true) return;
        if (SyncChanges().Count != 0 || Permissions.Any(p => (p.Key is MeshCoordinator.SyncInboundCapability or
            MeshCoordinator.SyncOutboundCapability) &&
            (peer.AllowedRemoteCapabilities ?? []).Contains(p.Key, StringComparer.OrdinalIgnoreCase) != (_dialog.Get(p.Field) is true)))
        {
            Feedback("Save the changes to sync access first.");
            return;
        }

        IReadOnlyList<MeshSyncSelection> choices;
        if (scope == MeshSyncScope.Files)
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storage?.CanOpen != true) { Feedback("File selection is unavailable on this device."); return; }
            var picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose a file up to 512 KiB", AllowMultiple = false
            });
            try
            {
                token.ThrowIfCancellationRequested();
                if (picked.Count != 1 || !CanAdmit) return;
                choices = await _viewModel.SyncChoicesAsync(peer, scope, picked[0], token);
            }
            finally { foreach (var file in picked) file.Dispose(); }
        }
        else
        {
            Feedback("Loading choices…");
            choices = await _viewModel.SyncChoicesAsync(peer, scope, null, token);
        }

        if (!CanAdmit || token.IsCancellationRequested) return;
        if (choices.Count == 0)
        {
            Feedback(scope switch
            {
                MeshSyncScope.Chat => "No eligible general chats are available to sync.",
                MeshSyncScope.Files => "This file is unavailable. Choose the file again.",
                _ => "The Space selector preference is unavailable."
            });
            return;
        }

        Feedback("");
        _syncChoices = choices;
        _dialog.Set("SyncLabels", choices.Select(choice => choice.Choice.DisplayName).ToArray());
        _dialog.Set("SyncIndex", choices.Count == 1 ? 0 : -1);
        _dialog.Set("SyncChosen", SelectedSyncItem() != null);
        _dialog.Set("SyncReview", scope switch
        {
            MeshSyncScope.Chat => "Send a text copy of one general chat. Attachments stay here.",
            MeshSyncScope.Files => "Send one copy to this device’s Mesh inbox.",
            _ => "Send your Space selector preference."
        });
        _dialog.Set("ReviewSync", true);
    }
}
