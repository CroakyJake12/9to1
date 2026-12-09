using Haven.Desktop.Services;
using HavenOS.Apps.Dev;
using LargeText = Haven.Desktop.Services.DeveloperManualSourceReadOwner.OriginalSelectedText;
using TextPage = Haven.Desktop.Services.DeveloperManualSourceReadOwner.SelectedTextPage;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private LargeText? _largeText;
    private TextPage? _largeTextPage;
    private string _largeTextStatus = "";

    private bool TryGetSelectedTextValue(string path, out object? value)
    {
        value = path switch
        {
            "LargeSourceVisible" => _largeText is not null,
            "StandardSourceVisible" => _largeText is null,
            "LargeSourceName" => _largeText?.RelativePath ?? "",
            "LargeSourceText" => _largeTextPage?.Text ?? "",
            "LargeSourceRange" => _largeTextPage is { } page
                ? $"Read-only · bytes {page.FirstByte + 1:N0}–{page.NextByte:N0} of {page.TotalBytes:N0}"
                : _largeTextStatus,
            "CanReadPreviousSourceSection" => !_pending && _largeTextPage?.FirstByte > 0,
            "CanReadNextSourceSection" => !_pending && _largeTextPage is { } current && current.NextByte < current.TotalBytes,
            _ => null
        };
        return value is not null;
    }

    private static bool IsLargeSourceCommand(string command) =>
        command is "dev.large-source-previous" or "dev.large-source-next" or "dev.large-source-close";

    private bool IsLargeSourceActionAvailable(string command) => command switch
    {
        "dev.large-source-previous" => _largeText is not null && _largeTextPage?.FirstByte > 0,
        "dev.large-source-next" => _largeText is not null && _largeTextPage is { } page && page.NextByte < page.TotalBytes,
        "dev.large-source-close" => _largeText is not null,
        _ => false
    };

    private ValueTask DispatchLargeSourceAsync(string command, CancellationToken token)
    {
        long generation;
        LargeText selected;
        TextPage? page;
        lock (_gate)
        {
            if (IsActionAvailable(command) != true || _largeText is not { } active) return ValueTask.CompletedTask;
            generation = _generation;
            selected = active;
            page = _largeTextPage;
            _pending = true;
        }
        try
        {
            return new(_work.RunAsync(async original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                try
                {
                    if (command == "dev.large-source-close")
                    {
                        await original.AwaitAsync(selected.DisposeAsync().AsTask()).ConfigureAwait(false);
                        await PublishAsync(original, () =>
                        {
                            if (!ReferenceEquals(_largeText, selected)) return;
                            _largeText = null; _largeTextPage = null; _largeTextStatus = "";
                        }).ConfigureAwait(false);
                        return;
                    }
                    var part = await original.AwaitAsync(InvokeOriginalSource(() => command == "dev.large-source-next"
                        ? selected.OpenNextPageAsync(page!.NextByte, token)
                        : selected.OpenPreviousPageAsync(page!.FirstByte, token))).ConfigureAwait(false);
                    await PublishAsync(original, () =>
                    {
                        if (ReferenceEquals(_largeText, selected) && ReferenceEquals(_largeTextPage, page))
                            _largeTextPage = part;
                    }).ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    original.Retain(error);
                    await PublishAsync(original, () =>
                    {
                        if (!ReferenceEquals(_largeText, selected)) return;
                        _largeTextPage = null;
                        _largeTextStatus = "The file changed or could no longer be read. Close it and open it again.";
                    }).ConfigureAwait(false);
                }
                finally
                {
                    lock (_gate) _pending = false;
                    if (IsCurrent(generation))
                        try { await PublishAsync(original, () => { }).ConfigureAwait(false); }
                        catch (Exception error) { original.Retain(error); }
                    original.ThrowRetained();
                }
            }));
        }
        catch { lock (_gate) _pending = false; throw; }
    }

    private async Task PublishSelectedLargeSourceAsync(DesktopOriginalWorkLifetime.Original original,
        DeveloperResolvedProject project, LargeText selected, Action verifyCurrentSelection, CancellationToken token)
    {
        var first = await original.AwaitAsync(InvokeOriginalSource(() => selected.OpenNextPageAsync(0, token))).ConfigureAwait(false);
        if (_largeText is { } prior)
            await original.AwaitAsync(prior.DisposeAsync().AsTask()).ConfigureAwait(false);
        await PublishAsync(original, () =>
        {
            if (_project.Reference != project.Reference || _project.Root != project.Root || _project.Repository != project.Repository)
                return;
            verifyCurrentSelection();
            _largeText = selected;
            _largeTextPage = first;
            _largeTextStatus = "";
            _workbenchPanel = "code";
            _status = "Opened the source read-only. Editing large files is not available yet.";
        }).ConfigureAwait(false);
    }
}
