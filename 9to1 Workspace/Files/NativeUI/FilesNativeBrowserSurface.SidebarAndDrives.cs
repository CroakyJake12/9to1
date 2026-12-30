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
        "9to1.Files.Drives.Open" or "9to1.Files.Drives.Close" or "9to1.Files.Drives.OpenLocal" => true,
        "9to1.Files.Drives.ConnectGoogle" => IsActionAvailable("9to1.Files.Drive.Connect") == true,
        "9to1.Files.Drives.DisconnectGoogle" => _driveAccount is not null,
        "9to1.Files.Tree.Toggle" or "9to1.Files.Tree.Open" => Available && _pendingMutation is null,
        _ => false
    };

    private string[] BuildRootChoices() =>
    [
        "9to1 (Local)",
        _driveAccount is not null ? "Google Drive" : "Google Drive (Connect)",
        "Customise Drives…"
    ];

    private int CurrentSelectedRootIndex => _customiseDrivesOpen ? 2 : InDrive ? 1 : 0;

    private bool TrySelectRoot(object? value)
    {
        if (value is not int index) return false;
        if (index == CurrentSelectedRootIndex) return true;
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
            "GoogleDriveStatusText" => _driveAccount is not null
                ? "Connected — ready to browse in Files."
                : "Connect your Google account to browse and manage Drive files.",
            "GoogleDriveActionLabel" => _driveAccount is not null ? "Open" : "Connect",
            "GoogleDriveDisconnected" => _driveAccount is null,
            _ => UnresolvedSidebarValue
        };
        return !ReferenceEquals(value, UnresolvedSidebarValue);
    }

    private static readonly object UnresolvedSidebarValue = new();

    private async Task InvokeSidebarTreeOrDriveAsync(string command, object? parameter, CancellationToken cancellationToken)
    {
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
                if (parameter is HostedItemMetadata folder && !InDrive)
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
