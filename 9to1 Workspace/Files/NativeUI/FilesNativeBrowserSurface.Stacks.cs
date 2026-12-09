using Haven.Application;
using HavenOS.Files.NativeHost;

namespace HavenOS.Files.NativeUI;

/// <summary>Original native Haven owner for a selected Files Stacks project; not a path opener.</summary>
public interface IFilesNativeStackOpenHost
{
    bool IsAvailable { get; }
    Task<bool> OpenOriginalAsync(FilesNativeBrowserPage page, HostedItemMetadata originalFolder,
        AuthenticatedResourceActor originalActor, Func<bool> selectionCurrent, Task originalSettlement,
        CancellationToken token);
}

public sealed partial class FilesNativeBrowserSurface
{
    private readonly IFilesNativeStackOpenHost? _stacks;

    private bool CanOpenStackSelection => !InDrive && _stacks?.IsAvailable == true &&
        _page is { IsTrash: false } original && _items.SelectedItem is HostedItemMetadata folder &&
        _browser.HasOriginalStacksSelection(original, folder, _originalActor, directChildOnly: true);
}
