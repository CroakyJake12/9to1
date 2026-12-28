using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class ChatComposerBindings
{
    private bool _fileTarget;
    private string _fileNotice = "";
    private object? _noticeOwner;

    internal void ShowFileTarget(bool active)
    {
        if (_fileTarget == active) return;
        _fileTarget = active;
        Refresh();
    }

    internal void FileNotice(string message)
    {
        if (_fileNotice.Length == 0 && message.Length == 0) return;
        _fileNotice = message;
        _noticeOwner = message.Length > 0 ? _source.ActionIdentity : null;
        Refresh();
    }

    private string CurrentFileNotice => _fileNotice.Length > 0 && Equals(_noticeOwner, _source.ActionIdentity)
        ? _fileNotice : "";
}

public sealed partial class ChatComposerCuiView
{
    private Func<string[], ValueTask>? _attachDrop;
    private bool _singleFileDrop, _dropping;
    private object? _dropOwner;
    private bool _trackingDrop;

    // Only an original attachment owner can opt in. A drag never dispatches
    // an authored path string and never starts a turn or grants file access.
    internal void BindFileDrop(Func<string[], ValueTask> attach, bool single = false)
    {
        if (_attachDrop is not null) throw new InvalidOperationException("This composer already has a drop owner.");
        _attachDrop = attach;
        _singleFileDrop = single;
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragEnterEvent, OfferFiles, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DragOverEvent, OfferFiles, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DragLeaveEvent, LeaveFiles, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DropEvent, DropFiles, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private bool LiveDropTarget => !_closing && !_disposed && IsEffectivelyVisible && IsEffectivelyEnabled &&
        this.IsAttachedToVisualTree() && _initializeTask is { IsCompletedSuccessfully: true };

    private bool CanDrop(object? expected) => LiveDropTarget && !_dropping && Source.HasAdd && !Source.IsSafetyLocked &&
        Equals(expected, Source.ActionIdentity);

    private void OfferFiles(object? sender, DragEventArgs args)
    {
        if (!LiveDropTarget || !args.DataTransfer.Contains(DataFormat.File)) return;
        if (!_trackingDrop)
        {
            _dropOwner = Source.ActionIdentity;
            _trackingDrop = true;
        }
        var accepted = CanDrop(_dropOwner) && args.DragEffects.HasFlag(DragDropEffects.Copy);
        args.Handled = true;
        args.DragEffects = accepted ? DragDropEffects.Copy : DragDropEffects.None;
        _bindings.ShowFileTarget(accepted);
    }

    private void LeaveFiles(object? sender, DragEventArgs args)
    {
        // The X11 backend confirms a rejected URI list with a format-only
        // leave and no permitted effect. Moving away retains Copy.
        var rejected = OperatingSystem.IsLinux() && _trackingDrop && LiveDropTarget &&
            args.DragEffects == DragDropEffects.None && args.DataTransfer.Contains(DataFormat.File) &&
            args.DataTransfer.Items.Count == 0 && Equals(_dropOwner, Source.ActionIdentity);
        EndFileDrop();
        if (rejected) _bindings.FileNotice("Choose individual local files. Folders and links aren’t supported.");
    }

    private void EndFileDrop()
    {
        _trackingDrop = false;
        _dropOwner = null;
        if (!_closing && !_disposed) _bindings.ShowFileTarget(false);
    }

    private static string? LocalPath(IStorageItem item) =>
        item is IStorageFile file && file.Path is { IsAbsoluteUri: true, IsFile: true, IsUnc: false } uri &&
        (uri.Host.Length == 0 || uri.IsLoopback) &&
        file.TryGetLocalPath() is { } path && Path.IsPathFullyQualified(path) && !path.StartsWith("//", StringComparison.Ordinal)
            ? path : null;

    private async void DropFiles(object? sender, DragEventArgs args)
    {
        if (!LiveDropTarget || !args.DataTransfer.Contains(DataFormat.File)) return;
        var expected = _trackingDrop ? _dropOwner : Source.ActionIdentity;
        var copy = args.DragEffects.HasFlag(DragDropEffects.Copy);
        args.Handled = true;
        args.DragEffects = DragDropEffects.None;
        EndFileDrop();
        if (!copy || !CanDrop(expected) || _attachDrop is not { } attach) return;
        try
        {
            // Native transfer data is valid only for this event. Obtain paths
            // now, but let the normal owner validate and import file content.
            var items = args.DataTransfer.TryGetFiles();
            if (items is not { Length: > 0 })
            {
                _bindings.FileNotice("Choose a local file with the + button.");
                return;
            }
            var paths = items.Select(LocalPath).OfType<string>().ToArray();
            if (paths.Length != items.Length)
            {
                _bindings.FileNotice("Drop individual local files. Folders and remote links can’t be attached.");
                return;
            }
            var unique = paths.Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray();
            if (_singleFileDrop && unique.Length > 1)
            {
                _bindings.FileNotice("Drop one file at a time here.");
                return;
            }
            if (!CanDrop(expected)) return;
            _dropping = true;
            args.DragEffects = DragDropEffects.Copy;
            _bindings.FileNotice("");
            await attach(unique);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceWarning("Composer file drop interrupted ({0}).", error.GetType().Name);
            if (LiveDropTarget && Equals(expected, Source.ActionIdentity))
                _bindings.FileNotice("Couldn’t finish the drop. Review the attachments and try choosing the file with +.");
        }
        finally { _dropping = false; }
    }
}
