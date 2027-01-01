using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using HavenOS.Files.NativeHost;

namespace HavenOS.Files.NativeUI;

public sealed partial class FilesNativeBrowserSurface
{
    private bool _customiseDrivesOpen;
    private readonly HashSet<Guid> _expandedTreeFolders = [];
    private readonly Dictionary<Guid, IReadOnlyList<HostedItemMetadata>> _treeChildren = [];

    private static bool IsSidebarTreeOrDriveCommand(string command) => command is
        "9to1.Files.Tree.Toggle" or "9to1.Files.Tree.Open" or
        "9to1.Files.Drives.Open" or "9to1.Files.Drives.Close" or
        "9to1.Files.Drives.OpenLocal" or "9to1.Files.Drives.ConnectGoogle" or
        "9to1.Files.Drives.DisconnectGoogle";

    private bool SidebarTreeOrDriveActionAvailable(string command) => command switch
    {
        "9to1.Files.Drives.Open" or "9to1.Files.Drives.Close" => Available,
        "9to1.Files.Drives.OpenLocal" => IsActionAvailable("9to1.Files.Home") == true,
        "9to1.Files.Drives.ConnectGoogle" => IsActionAvailable("9to1.Files.Drive.Connect") == true,
        "9to1.Files.Drives.DisconnectGoogle" => DriveActionAvailable("9to1.Files.Drive.Disconnect"),
        "9to1.Files.Tree.Toggle" => Available && _pendingMutation is null && !InDrive,
        "9to1.Files.Tree.Open" => Available && _pendingMutation is null && (!InDrive || DrivePageGrantCurrent),
        _ => false
    };

    private string[] BuildRootChoices() =>
    [
        "9to1 (Local)",
        "Google Drive",
        "Customise Drives…"
    ];

    private int CurrentSelectedRootIndex => _customiseDrivesOpen ? 2 : InDrive ? 1 : 0;

    private bool TrySelectRoot(object? value)
    {
        if (value is not int index || index is < 0 or > 2) return false;
        if (index == CurrentSelectedRootIndex) return true;
        if (!Available || _pendingMutation is not null) return false;
        if (index == 2)
        {
            _customiseDrivesOpen = true;
            Changed();
            return true;
        }
        _customiseDrivesOpen = false;
        Changed();
        if (index == 0)
            _ = InvokeFromNativeEventAsync("9to1.Files.Home");
        else if (index == 1)
            _ = InvokeFromNativeEventAsync("9to1.Files.Drive.Connect");
        return true;
    }

    private IReadOnlyList<HostedItemMetadata> BuildPinnedFolders()
    {
        var source = InDrive && _page is { IsTrash: false } cloud
            ? cloud.Items.Where(item => item.Kind == HostedItemKind.Folder).ToArray()
            : _page?.Locations ?? [];
        if (source.Count == 0) return [];
        // Show favourite/pinned folders first, falling back to the primary workspace folders.
        var pinnedNames = new[] { "Boards", "Write", "Stacks", "Canvas" };
        var preferred = source.Where(f => pinnedNames.Contains(f.Name, StringComparer.OrdinalIgnoreCase)).ToList();
        if (preferred.Count == 0)
            preferred.AddRange(source.Take(4));
        return preferred;
    }

    private IReadOnlyList<Dictionary<string, object?>> BuildFileTreeNodes()
    {
        var roots = InDrive && _page is { IsTrash: false } cloud
            ? cloud.Items.Where(item => item.Kind == HostedItemKind.Folder).ToArray()
            : _page?.Locations ?? [];
        if (roots.Count == 0) return [];
        var result = new List<Dictionary<string, object?>>();
        AppendTreeLevel(roots, 0, result);
        return result;
    }

    private void AppendTreeLevel(IReadOnlyList<HostedItemMetadata> folders, int depth, List<Dictionary<string, object?>> output)
    {
        if (depth > 3) return;
        foreach (var folder in folders)
        {
            var id = folder.Id.Value;
            var expanded = _expandedTreeFolders.Contains(id);
            output.Add(new Dictionary<string, object?>
            {
                ["Key"] = $"{depth}:{id}",
                ["Id"] = id.ToString(),
                ["Name"] = folder.Name,
                ["OpenName"] = $"Open {folder.Name}",
                ["Artwork"] = FileArtwork(folder),
                ["Indent"] = $"{depth * 14} 0 0 0",
                ["Chevron"] = expanded ? "icon:chevron-down" : "icon:chevron-right",
                ["CanExpand"] = !InDrive,
                ["ToggleLabel"] = expanded ? $"Collapse {folder.Name}" : $"Expand {folder.Name}",
                ["Selected"] = !_customiseDrivesOpen && _history.Count > _historyIndex && _historyIndex >= 0 && _history[_historyIndex].ID == id,
                ["Folder"] = folder
            });
            if (expanded && _treeChildren.TryGetValue(id, out var children) && children.Count > 0)
                AppendTreeLevel(children, depth + 1, output);
        }
    }

    private bool TryGetSidebarAndDrivesValue(string path, out object? value)
    {
        value = path switch
        {
            "RootChoices" => BuildRootChoices(),
            "SelectedRootIndex" => CurrentSelectedRootIndex,
            "CustomiseDrivesOpen" => _customiseDrivesOpen,
            "ShowFilesWorkspace" => !_customiseDrivesOpen,
            "ShowPinnedFolders" => WideSidebar && BuildPinnedFolders().Count > 0,
            "PinnedFolders" => BuildPinnedFolders(),
            "ShowFileTree" => WideSidebar && BuildFileTreeNodes().Count > 0,
            "TreeHeading" => InDrive ? "Google Drive" : "9to1 (Local)",
            "FileTreeNodes" => BuildFileTreeNodes(),
            "GoogleDriveStatusText" => _driveBusy ? "Checking Google Drive…"
                : _driveAccess is null ? FilesDriveAccess.StoreUnavailable
                : _driveAccess.LocalOnly ? "Local only mode is on. Your files on this device are available."
                : DriveGrantViewCurrent && _driveReconnect ? FilesDriveAuthorization.Reconnect
                : DriveIsTemporary && _driveVerified ? "Google Drive is available for this tab only. Closing this tab ends access."
                : DriveIsTemporary ? "Temporary sign-in for this tab. Open Drive to check access."
                : DriveGrantViewCurrent && _driveVerified ? "Google Drive responded. Open to refresh your files."
                : DriveGrantViewCurrent ? "Permission saved on this device. Open to check access."
                : HasLegacyDriveFile ? "Your previous sign-in file is unchanged. Connect again to use secure sign-in."
                : "Use your Google account to browse and manage Drive files.",
            "GoogleDriveActionLabel" => DriveGrantViewCurrent ? "Open" : "Connect",
            "GoogleDriveDisconnected" => !DriveGrantViewCurrent,
            _ => UnresolvedSidebarValue
        };
        return !ReferenceEquals(value, UnresolvedSidebarValue);
    }

    private static readonly object UnresolvedSidebarValue = new();

    private async Task InvokeSidebarTreeOrDriveAsync(string command, object? parameter, CancellationToken cancellationToken)
    {
        if (!SidebarTreeOrDriveActionAvailable(command)) return;
        switch (command)
        {
            case "9to1.Files.Drives.Open":
                _customiseDrivesOpen = true;
                Changed();
                return;
            case "9to1.Files.Drives.Close":
                _customiseDrivesOpen = false;
                Changed();
                return;
            case "9to1.Files.Drives.OpenLocal":
                _customiseDrivesOpen = false;
                Changed();
                await InvokeFromNativeEventAsync("9to1.Files.Home");
                return;
            case "9to1.Files.Drives.ConnectGoogle":
                _customiseDrivesOpen = false;
                Changed();
                await InvokeFromNativeEventAsync("9to1.Files.Drive.Connect");
                return;
            case "9to1.Files.Drives.DisconnectGoogle":
                await InvokeFromNativeEventAsync("9to1.Files.Drive.Disconnect");
                Changed();
                return;
            case "9to1.Files.Tree.Toggle":
            {
                if (parameter is not string rawId || !Guid.TryParse(rawId, out var folderId)) return;
                if (!_expandedTreeFolders.Add(folderId))
                {
                    _expandedTreeFolders.Remove(folderId);
                    Changed();
                    return;
                }
                Changed();
                if (!InDrive && !_treeChildren.ContainsKey(folderId))
                {
                    try
                    {
                        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
                        var subPage = await _browser.ListForBrowserAsync(_originalActor, folderId, token: linked.Token);
                        var subfolders = subPage.Items.Where(item => item.Kind == HostedItemKind.Folder).ToArray();
                        _treeChildren[folderId] = subfolders;
                        if (OriginalAlive()) Changed();
                    }
                    catch
                    {
                        _treeChildren[folderId] = [];
                    }
                }
                return;
            }
            case "9to1.Files.Tree.Open":
            {
                _customiseDrivesOpen = false;
                if (InDrive)
                {
                    await DispatchAsync("9to1.Files.OpenSidebarFolder", parameter, cancellationToken);
                    return;
                }
                if (parameter is HostedItemMetadata folder)
                {
                    var destination = (folder.Id.Value, folder.Name, false);
                    _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
                    _history.Add(destination);
                    _historyIndex = _history.Count - 1;
                    _query = "";
                    _search.Text = "";
                    await InvokeFromNativeEventAsync("9to1.Files.Refresh");
                }
                return;
            }
        }
    }
}
